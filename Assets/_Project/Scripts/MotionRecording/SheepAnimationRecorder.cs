using UnityEngine;

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine.UI;
using UnityEngine.XR;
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
        private const BodyParts Hands = BodyParts.LeftFrontFoot | BodyParts.RightFrontFoot;
        private static readonly string[] PartLabels = { "頭部", "左手", "右手" };
        private const float StableSeconds = 0.5f;

        private enum Phase { Idle, Ready, Countdown, Recording, Return, Complete }

        [Header("VR 來源與 NPC 目標")]
        [SerializeField] private Transform vrSheepRoot;
        [SerializeField] private Transform vrHeadTarget;
        [SerializeField] private Transform vrLeftFrontFootTarget;
        [SerializeField] private Transform vrRightFrontFootTarget;
        [SerializeField, Tooltip("指定 NPC 的 Animator 根節點，用來取得中立姿勢和匯出的 IK 路徑。")]
        private Animator npcAnimator;

        [Header("錄製")]
        [SerializeField] private string clipName = "look_left_01";
        [SerializeField, Tooltip("頭顯顯示的動作指示，也會寫入原始錄檔。")]
        private string takeInstructions = "";
        [SerializeField, Tooltip("只有勾選的部位會寫入動畫曲線。")]
        private BodyParts bodyParts = BodyParts.Head;
        [SerializeField, Min(0f), Tooltip("按開始後的準備時間。倒數結束時請保持中立姿勢。")]
        private float countdownSeconds = 3f;
        [SerializeField, Min(0f), Tooltip("動作秒數。到時會提示回正；設為 0 可由 A 手動提示回正。")]
        private float durationSeconds = 15f;
        [SerializeField, Min(0f), Tooltip("結尾最多等待手部回正的秒數。到時只確認有錄製的頭部，再結束。")]
        private float handReturnWaitSeconds = 3f;
        [SerializeField, Range(15, 90), Tooltip("輸出曲線的取樣率。")]
        private int samplesPerSecond = 60;

        [Header("匯出")]
        [SerializeField, Tooltip("留空時輸出到 Assets/_Project/Generated/SheepMotion/NewRecordings。")]
        private DefaultAsset outputFolder;
        [SerializeField, Tooltip("要匯出的起訖秒數。終點設為 0 時保留到錄製結束。")]
        private Vector2 exportRange;
        [SerializeField, Tooltip("循環播放。適合首尾姿勢接近的步態或咀嚼片段。")]
        private bool loop;
        [SerializeField, Tooltip("同時錄製頭部與手部時，分成頭部和手部兩個 .anim。左右手合在同一個檔案。")]
        private bool splitByBodyPart = true;

        private sealed class Track
        {
            public Transform Source;
            public int Part;
            public string Path;
            public Vector3 RestPosition;
            public Quaternion RestRotation;
            public Matrix4x4 NpcRootToParent;
            public Quaternion NpcRootRotationInParent;
            public Pose HoldPose;
            public float PositionError;
            public float AngleError;
            public bool Aligned;
            public readonly List<Pose> Samples = new List<Pose>();
        }

        [Serializable]
        private struct SourceFrame
        {
            public float time;
            public Pose head;
            public Pose leftHand;
            public Pose rightHand;
        }

        [Serializable]
        private sealed class SourceTake
        {
            public int version = 1;
            public string coordinateSpace = "TrackingSpace";
            public string clipName;
            public string instructions;
            public float expectedSeconds;
            public float returnRequestedSeconds = -1f;
            public bool forced;
            public bool handReturnTimedOut;
            public SourceFrame neutral;
            public List<SourceFrame> samples = new List<SourceFrame>();
        }

        private readonly List<Track> tracks = new List<Track>(3);
        private readonly List<float> times = new List<float>();
        private Transform captureRoot;
        private double startTime;
        private Phase phase;
        private bool Busy => phase != Phase.Idle && phase != Phase.Complete;
        private bool calibrated;
        private bool calibrationRequested;
        private double stableSince = -1;
        private double countdownUntil;
        private double completionUntil;
        private readonly Pose[] neutralTargets = new Pose[3];
        private readonly Pose[] neutralGuidePoses = new Pose[3];
        private SourceFrame neutralAnchors;
        private SourceTake sourceTake;
        private bool rawSaved;
        private string status = "請先設定準備姿勢";
        private Text instructionText;
        private GameObject hud;
        private GameObject alignmentGuides;
        private Material guideMaterial;
        private readonly LineRenderer[] goalMarkers = new LineRenderer[3];
        private readonly LineRenderer[] currentMarkers = new LineRenderer[3];
        private readonly StringBuilder alignmentText = new StringBuilder(120);
        private static readonly Color AlignedColor = new Color(0.27f, 1f, 0.55f);
        private static readonly Color UnalignedColor = new Color(1f, 0.70f, 0.24f);
        private static readonly Color CurrentColor = new Color(0.45f, 0.84f, 1f);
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

        /// <summary>Arms the take. Recording starts once the selected targets are steady through the countdown.</summary>
        [ContextMenu("準備錄製")]
        public void StartCapture()
        {
            if (!Application.isPlaying || Busy) return;
            if (!calibrated || vrSheepRoot == null || npcAnimator == null || bodyParts == 0)
            {
                status = "請先設定準備姿勢、NPC Animator，並選擇錄製部位。";
                return;
            }
            if (!TryGetOutput(out _, out _)) return;

            var selectedTracks = new List<Track>(3);
            Transform[] sources = { vrHeadTarget, vrLeftFrontFootTarget, vrRightFrontFootTarget };
            Transform npcRoot = npcAnimator.transform;
            for (int i = 0; i < sources.Length; i++)
            {
                if ((bodyParts & (BodyParts)(1 << i)) == 0) continue;
                Transform destination = npcRoot.Find(NpcTargetPaths[i]);
                if (!IsAvailable(sources[i]) || destination == null)
                {
                    status = $"缺少 {PartLabels[i]} 的 VR Target 或 NPC 路徑。";
                    return;
                }

                selectedTracks.Add(new Track
                {
                    Part = i,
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
            rawSaved = false;
            sourceTake = new SourceTake
            {
                clipName = clipName.Trim(),
                instructions = takeInstructions,
                expectedSeconds = durationSeconds,
                neutral = neutralAnchors
            };
            stableSince = -1;
            phase = Phase.Ready;
            status = "請回到準備姿勢";
        }

        private Transform trackingSpace;
        private Transform headAnchor;
        private Transform leftAnchor;
        private Transform rightAnchor;

        /// <summary>Updates the shared neutral pose and restarts alignment for an armed take.</summary>
        private void Calibrate()
        {
            trackingSpace = transform.Find("TrackingSpace");
            headAnchor = transform.Find("TrackingSpace/CenterEyeAnchor");
            leftAnchor = transform.Find("TrackingSpace/LeftHandAnchor");
            rightAnchor = transform.Find("TrackingSpace/RightHandAnchor");
            if (!IsAvailable(vrSheepRoot) || !IsAvailable(vrHeadTarget) ||
                !IsAvailable(vrLeftFrontFootTarget) || !IsAvailable(vrRightFrontFootTarget) || !AnchorsAvailable())
            {
                status = "找不到 V6 羊或頭顯／雙手 Anchor，無法校正。";
                return;
            }

            neutralTargets[0] = ReadPose(vrSheepRoot, vrHeadTarget);
            neutralTargets[1] = ReadPose(vrSheepRoot, vrLeftFrontFootTarget);
            neutralTargets[2] = ReadPose(vrSheepRoot, vrRightFrontFootTarget);
            neutralGuidePoses[0] = ReadPose(vrSheepRoot, headAnchor);
            neutralGuidePoses[1] = ReadPose(vrSheepRoot, leftAnchor);
            neutralGuidePoses[2] = ReadPose(vrSheepRoot, rightAnchor);
            neutralAnchors = ReadSourceFrame(0);
            calibrated = true;
            if (phase == Phase.Ready || phase == Phase.Countdown)
            {
                sourceTake.neutral = neutralAnchors;
                stableSince = -1;
                phase = Phase.Ready;
            }
            status = "準備姿勢已設定。";
        }

        private bool AnchorsAvailable() => IsAvailable(trackingSpace) && IsAvailable(headAnchor)
            && IsAvailable(leftAnchor) && IsAvailable(rightAnchor);

        private static bool IsAvailable(Transform value) => value != null && value.gameObject.activeInHierarchy;

        private static Pose ReadPose(Transform space, Transform target) =>
            new Pose(space.InverseTransformPoint(target.position), Quaternion.Inverse(space.rotation) * target.rotation);

        private SourceFrame ReadSourceFrame(float time) => new SourceFrame
        {
            time = time,
            head = ReadPose(trackingSpace, headAnchor),
            leftHand = ReadPose(trackingSpace, leftAnchor),
            rightHand = ReadPose(trackingSpace, rightAnchor)
        };

        private void LateUpdate()
        {
            if (calibrationRequested)
            {
                calibrationRequested = false;
                Calibrate();
            }

            double now = Time.realtimeSinceStartupAsDouble;
            if (Busy) AdvanceTake(now);
            UpdateAlignmentGuides();
            UpdateHud(now);
        }

        /// <summary>Advances the guided take while keeping actual frame times for conversion and export.</summary>
        private void AdvanceTake(double now)
        {
            if (!IsAvailable(captureRoot) || !AnchorsAvailable() || tracks.Exists(track => !IsAvailable(track.Source)))
            {
                StopAndExport();
                status = "VR Target 中斷，已結束本輪。";
                return;
            }

            if (phase == Phase.Ready || phase == Phase.Countdown)
            {
                if (!IsNeutral(now))
                {
                    phase = Phase.Ready;
                    return;
                }
                if (phase == Phase.Ready)
                {
                    phase = Phase.Countdown;
                    countdownUntil = now + countdownSeconds;
                }
                if (now < countdownUntil)
                {
                    status = $"準備　{Mathf.CeilToInt((float)(countdownUntil - now))}";
                    return;
                }
                phase = Phase.Recording;
                startTime = now;
                stableSince = -1;
            }

            float time = (float)(now - startTime);
            if (times.Count == 0 || time > times[times.Count - 1])
            {
                foreach (Track track in tracks)
                {
                    Pose pose = ReadPose(captureRoot, track.Source);
                    Pose neutral = neutralTargets[track.Part];
                    track.Samples.Add(new Pose(
                        track.NpcRootToParent.MultiplyPoint3x4(track.RestPosition + pose.position - neutral.position),
                        track.NpcRootRotationInParent * pose.rotation * Quaternion.Inverse(neutral.rotation) * track.RestRotation));
                }
                times.Add(time);
                sourceTake.samples.Add(ReadSourceFrame(time));
            }

            if (phase == Phase.Recording && durationSeconds > 0f && time >= durationSeconds)
                RequestReturn();
            if (phase == Phase.Return)
            {
                if (IsNeutral(now))
                {
                    FinishTake(false);
                }
                else if (!sourceTake.handReturnTimedOut && time - sourceTake.returnRequestedSeconds >= handReturnWaitSeconds &&
                    tracks.Exists(track => track.Part != 0))
                {
                    sourceTake.handReturnTimedOut = true;
                    stableSince = -1;
                    if (!tracks.Exists(track => track.Part == 0))
                        FinishTake(false);
                    else
                        status = "雙手可以放鬆，請頭部回正";
                }
            }
            else
            {
                status = durationSeconds > 0f
                    ? $"錄製中　剩 {Mathf.CeilToInt(Mathf.Max(0f, durationSeconds - time))} 秒"
                    : $"錄製中　{time:0.0} 秒";
            }
        }

        private bool HandReturn(Track track) => phase == Phase.Return && track.Part != 0;

        private float PositionTolerance(Track track) => track.Part == 0 ? 0.035f : HandReturn(track) ? 0.10f : 0.05f;

        /// <summary>Requires every selected target to stay near the shared reference for a continuous hold.</summary>
        private bool IsNeutral(double now)
        {
            bool movedDuringHold = false;
            Track firstUnaligned = null;
            foreach (Track track in tracks)
            {
                bool handReturn = HandReturn(track);
                if (handReturn && sourceTake.handReturnTimedOut) continue;

                Pose pose = ReadPose(captureRoot, track.Source);
                Pose neutral = neutralTargets[track.Part];
                float angleTolerance = track.Part == 0 ? 8f : handReturn ? 25f : 12f;
                track.PositionError = Vector3.Distance(pose.position, neutral.position);
                track.AngleError = Quaternion.Angle(pose.rotation, neutral.rotation);
                track.Aligned = track.PositionError <= PositionTolerance(track) && track.AngleError <= angleTolerance;
                if (!track.Aligned)
                {
                    firstUnaligned ??= track;
                    continue;
                }
                float holdDistance = handReturn ? 0.03f : 0.015f;
                float holdAngle = handReturn ? 8f : 4f;
                if (stableSince >= 0 && (Vector3.Distance(pose.position, track.HoldPose.position) > holdDistance ||
                    Quaternion.Angle(pose.rotation, track.HoldPose.rotation) > holdAngle))
                    movedDuringHold = true;
            }

            if (firstUnaligned != null)
            {
                stableSince = -1;
                status = $"請回正：{PartLabels[firstUnaligned.Part]}";
                return false;
            }

            if (stableSince < 0 || movedDuringHold)
            {
                stableSince = now;
                foreach (Track track in tracks) track.HoldPose = ReadPose(captureRoot, track.Source);
            }
            status = "請保持準備姿勢";
            return now - stableSince >= StableSeconds;
        }

        private void RequestReturn()
        {
            if (phase != Phase.Recording) return;
            sourceTake.returnRequestedSeconds = (float)(Time.realtimeSinceStartupAsDouble - startTime);
            stableSince = -1;
            phase = Phase.Return;
            status = "請回到準備姿勢";
        }

        /// <summary>Ends the take immediately and exports every usable frame, including an unfinished return.</summary>
        [ContextMenu("強制停止並匯出")]
        public void StopAndExport()
        {
            if (Busy) FinishTake(true);
        }

        private void FinishTake(bool forced)
        {
            phase = Phase.Complete;
            completionUntil = Time.realtimeSinceStartupAsDouble + 4;
            takeReady = times.Count >= 2;
            if (!takeReady)
            {
                status = "已停止，這輪沒有足夠的錄製資料。";
                return;
            }

            sourceTake.forced = forced;
            status = ExportLastTake(forced)
                ? (forced ? "已強制停止並匯出" : sourceTake.handReturnTimedOut ? "已匯出，雙手回正已逾時" : "完成，已匯出")
                : "錄製已停止，請確認匯出設定";
        }

        private bool ShowAlignment => phase == Phase.Ready || phase == Phase.Countdown || phase == Phase.Return;

        /// <summary>Places calibrated rings and live crosshairs in the room for the selected channels.</summary>
        private void UpdateAlignmentGuides()
        {
            bool visible = ShowAlignment && IsAvailable(captureRoot) && AnchorsAvailable();
            if (visible && alignmentGuides == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) return;
                guideMaterial = new Material(shader);
                alignmentGuides = new GameObject("VR Recording Alignment Guides");
                alignmentGuides.transform.SetParent(transform, false);
            }
            if (alignmentGuides == null) return;
            alignmentGuides.SetActive(visible);
            if (!visible) return;

            int selected = 0;
            foreach (Track track in tracks)
            {
                if (HandReturn(track) && sourceTake.handReturnTimedOut) continue;
                int part = track.Part;
                selected |= 1 << part;
                goalMarkers[part] ??= CreateMarker(part, true);
                currentMarkers[part] ??= CreateMarker(part, false);
                float projection = part == 0 ? 0.85f : 0.07f;
                Pose reference = neutralGuidePoses[part];
                Vector3 targetPoint = captureRoot.TransformPoint(reference.position + reference.rotation * Vector3.forward * projection);
                Quaternion targetRotation = captureRoot.rotation * reference.rotation;
                Transform anchor = GuideAnchor(part);
                goalMarkers[part].transform.SetPositionAndRotation(targetPoint, targetRotation);
                currentMarkers[part].transform.SetPositionAndRotation(anchor.position + anchor.forward * projection, anchor.rotation);
                Color goalColor = track.Aligned ? AlignedColor : UnalignedColor;
                goalMarkers[part].startColor = goalMarkers[part].endColor = goalColor;
            }

            for (int i = 0; i < goalMarkers.Length; i++)
            {
                if (goalMarkers[i] == null) continue;
                bool included = (selected & (1 << i)) != 0;
                goalMarkers[i].gameObject.SetActive(included);
                currentMarkers[i].gameObject.SetActive(included);
            }
        }

        private Transform GuideAnchor(int part) => part == 0 ? headAnchor : part == 1 ? leftAnchor : rightAnchor;

        /// <summary>Describes the largest position correction from the wearer's current point of view.</summary>
        private string AlignmentDirection(Track track)
        {
            if (track.PositionError <= PositionTolerance(track)) return "轉向";

            Vector3 goal = captureRoot.TransformPoint(neutralGuidePoses[track.Part].position);
            Vector3 delta = headAnchor.InverseTransformDirection(goal - GuideAnchor(track.Part).position);
            if (delta.sqrMagnitude < 0.0001f) return "轉向";
            float x = Mathf.Abs(delta.x);
            float y = Mathf.Abs(delta.y);
            if (x >= y && x >= Mathf.Abs(delta.z)) return delta.x < 0f ? "向左" : "向右";
            if (y >= Mathf.Abs(delta.z)) return delta.y < 0f ? "向下" : "向上";
            return delta.z < 0f ? "向後" : "向前";
        }

        private LineRenderer CreateMarker(int part, bool goal)
        {
            var marker = new GameObject($"{PartLabels[part]} {(goal ? "Goal" : "Current")}", typeof(LineRenderer));
            marker.transform.SetParent(alignmentGuides.transform, false);
            var line = marker.GetComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.sharedMaterial = guideMaterial;
            line.startColor = line.endColor = goal ? UnalignedColor : CurrentColor;
            line.widthMultiplier = part == 0 ? 0.004f : 0.003f;
            float radius = part == 0 ? 0.06f : 0.045f;
            if (goal)
            {
                const int segments = 28;
                var points = new Vector3[segments + 2];
                for (int i = 0; i <= segments; i++)
                {
                    float angle = 2f * Mathf.PI * i / segments;
                    points[i] = new Vector3(Mathf.Sin(angle), Mathf.Cos(angle), 0f) * radius;
                }
                points[segments + 1] = Vector3.up * (radius * 1.4f);
                line.positionCount = points.Length;
                line.SetPositions(points);
            }
            else
            {
                radius *= 0.6f;
                line.positionCount = 5;
                line.SetPositions(new[] { Vector3.left * radius, Vector3.right * radius, Vector3.zero,
                    Vector3.down * radius, Vector3.up * radius });
            }
            return line;
        }

        /// <summary>Shows concise capture instructions on a head-relative world-space canvas in the Editor.</summary>
        private void UpdateHud(double now)
        {
            bool visible = Busy || (phase == Phase.Complete && now < completionUntil);
            if (visible && hud == null && headAnchor != null) CreateHud();
            if (hud == null) return;
            if (hud.activeSelf != visible) hud.SetActive(visible);
            if (!visible) return;

            string duration = sourceTake.expectedSeconds > 0 ? $"{sourceTake.expectedSeconds:0.#} 秒" : "手動結束";
            string information = string.IsNullOrWhiteSpace(sourceTake.instructions) ? "" : $"\n{sourceTake.instructions}";
            alignmentText.Clear();
            if (ShowAlignment)
            {
                alignmentText.Append('\n');
                bool first = true;
                foreach (Track track in tracks)
                {
                    if (!first) alignmentText.Append("   ");
                    first = false;
                    alignmentText.Append(PartLabels[track.Part]).Append(' ');
                    if (HandReturn(track) && sourceTake.handReturnTimedOut)
                        alignmentText.Append("可放鬆");
                    else if (track.Aligned)
                        alignmentText.Append("<color=#74FFAA>OK</color>");
                    else
                        alignmentText.Append("<color=#FFBF62>").Append(AlignmentDirection(track)).Append(' ')
                            .Append(Mathf.RoundToInt(track.PositionError * 100f))
                            .Append("cm/").Append(Mathf.RoundToInt(track.AngleError)).Append("°</color>");
                }
            }
            string text = $"{sourceTake.clipName} · {duration}{information}\n{status}{alignmentText}";
            if (instructionText.text != text) instructionText.text = text;
        }

        private void CreateHud()
        {
            hud = new GameObject("VR Recording HUD", typeof(RectTransform), typeof(Canvas));
            var canvas = hud.GetComponent<Canvas>();
            hud.transform.SetParent(transform, false);
            var panel = new GameObject("Recording Status", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            var rect = (RectTransform)panel.transform;
            rect.SetParent(hud.transform, false);
            rect.sizeDelta = new Vector2(880, 320);
            if (XRSettings.isDeviceActive || OVRManager.isHmdPresent)
            {
                // A head-relative world canvas gives the HUD a stable screen position in both eyes.
                canvas.renderMode = RenderMode.WorldSpace;
                hud.transform.SetParent(headAnchor, false);
                hud.transform.localPosition = new Vector3(0f, 0.27f, 1.2f);
                hud.transform.localScale = Vector3.one * 0.001f;
                ((RectTransform)hud.transform).sizeDelta = rect.sizeDelta;
            }
            else
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 50;
                var scaler = hud.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
                rect.pivot = new Vector2(0.5f, 1f);
                rect.anchoredPosition = new Vector2(0f, -46f);
            }
            var background = panel.GetComponent<Image>();
            background.color = new Color(0.04f, 0.055f, 0.075f, 0.9f);
            background.raycastTarget = false;

            var label = new GameObject("Instructions", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            instructionText = label.GetComponent<Text>();
            var labelRect = instructionText.rectTransform;
            labelRect.SetParent(rect, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(20, 10);
            labelRect.offsetMax = new Vector2(-20, -10);
            instructionText.font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft JhengHei", "Microsoft YaHei", "Arial" }, 42);
            instructionText.fontSize = 42;
            instructionText.resizeTextForBestFit = true;
            instructionText.resizeTextMinSize = 30;
            instructionText.resizeTextMaxSize = 42;
            instructionText.alignment = TextAnchor.MiddleCenter;
            instructionText.color = Color.white;
            instructionText.raycastTarget = false;
        }

        private void OnDisable()
        {
            if (hud != null) hud.SetActive(false);
            if (alignmentGuides != null) alignmentGuides.SetActive(false);
            if (Busy)
            {
                phase = Phase.Idle;
                status = "錄製已中斷。";
            }
        }

        private void OnDestroy()
        {
            if (hud != null) Destroy(hud);
            if (alignmentGuides != null) Destroy(alignmentGuides);
            if (guideMaterial != null) Destroy(guideMaterial);
        }


        /// <summary>Exports the take or another selected range without overwriting prior assets.</summary>
        private bool ExportLastTake(bool fullRange = false)
        {
            if (!TryGetOutput(out string folder, out string name)) return false;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                Directory.CreateDirectory(folder);
                AssetDatabase.Refresh();
            }
            if (!rawSaved)
            {
                string sourcePath = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{sourceTake.clipName}.motion.json");
                File.WriteAllText(sourcePath, JsonUtility.ToJson(sourceTake));
                AssetDatabase.ImportAsset(sourcePath);
                rawSaved = true;
            }

            float recordedEnd = times[times.Count - 1];
            float start = fullRange ? 0f : Mathf.Clamp(exportRange.x, 0f, recordedEnd);
            float end = !fullRange && exportRange.y > 0f ? Mathf.Min(exportRange.y, recordedEnd) : recordedEnd;
            if (end <= start)
            {
                Debug.LogWarning("匯出終點必須晚於起點，並包含在這次錄製中。", this);
                return false;
            }

            float length = end - start;
            int frameCount = Mathf.Max(2, Mathf.CeilToInt(length * samplesPerSecond) + 1);
            var outputTimes = new float[frameCount];
            for (int i = 0; i < frameCount; i++)
                outputTimes[i] = length * i / (frameCount - 1);

            if (splitByBodyPart && tracks.Count > 1 && tracks.Exists(track => track.Part == 0))
            {
                SaveClip(folder, $"{name}_head", start, outputTimes, BodyParts.Head);
                SaveClip(folder, $"{name}_hands", start, outputTimes, Hands);
            }
            else
            {
                SaveClip(folder, name, start, outputTimes, BodyParts.Head | Hands);
            }
            return true;
        }

        private bool TryGetOutput(out string folder, out string name)
        {
            name = clipName?.Trim();
            folder = outputFolder != null ? AssetDatabase.GetAssetPath(outputFolder) : DefaultOutputFolder;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                status = "請輸入有效的動畫名稱。";
                return false;
            }

            if ((!folder.StartsWith("Assets/", StringComparison.Ordinal) && folder != "Assets") ||
                (outputFolder != null && !AssetDatabase.IsValidFolder(folder)))
            {
                status = "請指定 Assets 底下的匯出資料夾。";
                return false;
            }
            return true;
        }

        /// <summary>Writes the captured targets belonging to the requested body group.</summary>
        private void SaveClip(string folder, string name, float start, float[] outputTimes, BodyParts parts)
        {
            var clip = new AnimationClip { name = name, frameRate = samplesPerSecond };
            foreach (Track track in tracks)
                if ((parts & (BodyParts)(1 << track.Part)) != 0) WriteTrack(clip, track, start, outputTimes);

            clip.EnsureQuaternionContinuity();
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{name}.anim");
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssetIfDirty(clip);
            lastExport = clip;
            Debug.Log($"已匯出 {path}，{clip.length:0.00} 秒。", this);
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
                using (new EditorGUI.DisabledScope(recorder.Busy))
                    DrawDefaultInspector();

                EditorGUILayout.HelpBox(recorder.status, MessageType.Info);
                if (recorder.Busy || recorder.calibrationRequested) Repaint();

                using (new EditorGUI.DisabledScope(!Application.isPlaying))
                {
                    if (!recorder.Busy || recorder.phase == Phase.Ready || recorder.phase == Phase.Countdown)
                    {
                        using (new EditorGUI.DisabledScope(recorder.calibrationRequested))
                            if (GUILayout.Button("設定準備姿勢")) recorder.calibrationRequested = true;
                    }

                    if (recorder.Busy)
                    {
                        if (recorder.phase == Phase.Recording && GUILayout.Button("提早結束，等待回正"))
                            recorder.RequestReturn();
                        if (GUILayout.Button("強制停止並匯出"))
                            recorder.StopAndExport();
                    }
                    else
                    {
                        using (new EditorGUI.DisabledScope(!recorder.calibrated || recorder.calibrationRequested))
                            if (GUILayout.Button("準備錄製")) recorder.StartCapture();
                        if (recorder.takeReady && GUILayout.Button("以目前設定重新匯出上一段"))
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
