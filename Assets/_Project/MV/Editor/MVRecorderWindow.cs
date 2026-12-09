using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LiveStock.MV.Editor
{
    /// <summary>
    /// MV 錄影工具：勾選舞蹈 × 佈景 × 鏡頭，一鍵批次錄影。
    /// 同一次播放同時錄多個鏡頭（每個鏡頭一支 MP4），所以同一個 take 的所有鏡頭影格完全對齊，方便剪輯。
    /// 輸出：專案資料夾/Recordings/&lt;舞蹈&gt;/&lt;佈景&gt;_takeNN/&lt;鏡頭&gt;.mp4
    /// </summary>
    public sealed class MVRecorderWindow : EditorWindow
    {
        private static readonly int[] Heights = { 720, 1080, 1440, 2160 };
        private static readonly string[] HeightLabels = { "720p", "1080p", "1440p", "4K (2160p)" };
        private static readonly int[] Rates = { 24, 30, 60, 120 };
        private static readonly string[] RateLabels = { "24 fps", "30 fps", "60 fps（可做 2 倍慢動作）", "120 fps（可做 4 倍慢動作）" };

        [SerializeField] private List<bool> danceOn = new List<bool>();
        [SerializeField] private List<bool> setOn = new List<bool>();
        [SerializeField] private List<bool> shotOn = new List<bool>();
        [SerializeField] private int heightIndex = 1;
        [SerializeField] private int rateIndex = 2;
        [SerializeField] private bool dancers = true;
        [SerializeField] private bool effects = true;
        [SerializeField] private bool captureAudio = true;
        [SerializeField] private int maxPerPass = 8;
        [SerializeField] private float testSeconds;
        private Vector2 scroll;

        [MenuItem("LiveStock/MV/MV 錄影工具")]
        public static void Open() => GetWindow<MVRecorderWindow>("MV 錄影工具");

        private void OnInspectorUpdate() => Repaint();

        private void OnGUI()
        {
            if (MVRecordingRunner.Active)
            {
                DrawProgress();
                return;
            }

            var studio = FindFirstObjectByType<MVStudio>();
            if (studio == null)
            {
                EditorGUILayout.HelpBox("目前場景沒有 MVStudio。", MessageType.Info);
                if (GUILayout.Button("開啟 MV_Studio 場景") && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    EditorSceneManager.OpenScene(MVStudioBuilder.ScenePath);
                return;
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            Sync(danceOn, studio.dances.Count, 0);
            Sync(setOn, studio.sets.Count, 0);
            Sync(shotOn, studio.shots.Count, -1);

            EditorGUILayout.LabelField("舞蹈", EditorStyles.boldLabel);
            for (int i = 0; i < studio.dances.Count; i++)
            {
                var d = studio.dances[i];
                string len = d.director != null && d.director.playableAsset != null ? $"（{d.director.playableAsset.duration:0}s）" : "";
                danceOn[i] = EditorGUILayout.ToggleLeft(d.name + len, danceOn[i]);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("佈景", EditorStyles.boldLabel);
            for (int i = 0; i < studio.sets.Count; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    setOn[i] = EditorGUILayout.ToggleLeft(studio.sets[i].name, setOn[i]);
                    if (GUILayout.Button("預覽", GUILayout.Width(50)))
                    {
                        studio.Apply(i, studio.danceIndex, studio.showBackupDancers, studio.showEffects);
                        EditorSceneManager.MarkSceneDirty(studio.gameObject.scene);
                    }
                }
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("鏡頭", EditorStyles.boldLabel);
                if (GUILayout.Button("全選", GUILayout.Width(50))) for (int i = 0; i < shotOn.Count; i++) shotOn[i] = true;
                if (GUILayout.Button("全不選", GUILayout.Width(60))) for (int i = 0; i < shotOn.Count; i++) shotOn[i] = false;
            }
            for (int i = 0; i < studio.shots.Count; i++)
                shotOn[i] = EditorGUILayout.ToggleLeft(studio.shots[i].name, shotOn[i]);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("輸出", EditorStyles.boldLabel);
            heightIndex = EditorGUILayout.Popup("解析度", heightIndex, HeightLabels);
            rateIndex = EditorGUILayout.Popup("影格率", rateIndex, RateLabels);
            dancers = EditorGUILayout.Toggle("伴舞羊", dancers);
            effects = EditorGUILayout.Toggle("特效", effects);
            captureAudio = EditorGUILayout.Toggle(new GUIContent("錄音樂（第一個鏡頭）", "Timeline 的 Music 軌有放音樂才有聲音。"), captureAudio);
            maxPerPass = EditorGUILayout.IntSlider(new GUIContent("每次最多同時錄", "同時錄太多支可能超過顯示卡的編碼器上限；失敗時調低。"), maxPerPass, 1, 8);
            testSeconds = EditorGUILayout.FloatField(new GUIContent("只錄前 N 秒（0 = 整首）", "先錄短片測試用。"), testSeconds);

            var batch = BuildBatch(studio);
            EditorGUILayout.Space();
            double seconds = batch.jobs.Sum(j => JobSeconds(studio, j, batch));
            EditorGUILayout.HelpBox(
                $"共 {batch.jobs.Count} 次播放、{batch.jobs.Sum(j => j.shots.Count)} 支影片，內容總長約 {seconds / 60:0.0} 分鐘。\n" +
                "錄影時遊戲會慢於即時（固定影格率），請保持 Unity 開著。\n輸出到：專案資料夾/Recordings/",
                MessageType.None);

            using (new EditorGUI.DisabledScope(batch.jobs.Count == 0 || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("開始錄影", GUILayout.Height(32)) && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    MVRecordingRunner.Begin(batch);
            }
            if (GUILayout.Button("打開 Recordings 資料夾"))
            {
                Directory.CreateDirectory(MVRecordingRunner.RecordingsRoot);
                EditorUtility.RevealInFinder(MVRecordingRunner.RecordingsRoot + "/");
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawProgress()
        {
            var batch = MVRecordingRunner.Load();
            EditorGUILayout.LabelField("錄影中…", EditorStyles.boldLabel);
            if (batch != null && batch.jobs.Count > 0)
            {
                var job = batch.jobs[0];
                EditorGUILayout.LabelField($"第 {batch.total - batch.jobs.Count + 1} / {batch.total} 次播放");
                EditorGUILayout.LabelField("輸出：" + job.folder);
                EditorGUILayout.LabelField("鏡頭：" + string.Join("、", job.shotNames));
                var rect = GUILayoutUtility.GetRect(18, 18, GUILayout.ExpandWidth(true));
                EditorGUI.ProgressBar(rect, MVRecordingRunner.Progress, $"{MVRecordingRunner.Progress * 100f:0}%");
            }
            EditorGUILayout.Space();
            if (GUILayout.Button("停止全部錄影")) MVRecordingRunner.Abort("使用者停止");
        }

        private MVRecordingRunner.Batch BuildBatch(MVStudio studio)
        {
            var batch = new MVRecordingRunner.Batch
            {
                height = Heights[heightIndex], fps = Rates[rateIndex], dancers = dancers, effects = effects,
                audio = captureAudio, testSeconds = Mathf.Max(0f, testSeconds),
            };
            batch.width = Mathf.RoundToInt(batch.height * 16f / 9f / 2f) * 2;
            var shots = Enumerable.Range(0, studio.shots.Count).Where(i => shotOn[i]).ToList();
            if (shots.Count == 0) return batch;

            for (int d = 0; d < studio.dances.Count; d++)
            {
                if (!danceOn[d]) continue;
                for (int s = 0; s < studio.sets.Count; s++)
                {
                    if (!setOn[s]) continue;
                    string folder = NextTakeFolder(studio.dances[d].name, SetFolderName(studio.sets[s]), batch.jobs);
                    for (int i = 0; i < shots.Count; i += maxPerPass)
                    {
                        var group = shots.Skip(i).Take(maxPerPass).ToList();
                        batch.jobs.Add(new MVRecordingRunner.Job
                        {
                            dance = d, set = s, folder = folder, shots = group,
                            shotNames = group.Select(g => studio.shots[g].name).ToList(),
                        });
                    }
                }
            }
            batch.total = batch.jobs.Count;
            return batch;
        }

        private static double JobSeconds(MVStudio studio, MVRecordingRunner.Job job, MVRecordingRunner.Batch batch)
        {
            var asset = studio.dances[job.dance].director != null ? studio.dances[job.dance].director.playableAsset : null;
            double len = asset != null ? asset.duration : 0;
            return batch.testSeconds > 0 ? Math.Min(len, batch.testSeconds) : len;
        }

        private static string SetFolderName(MVStudio.SetEntry set)
        {
            string n = set.root != null ? set.root.name : set.name;
            var parts = n.Split('_');
            return parts.Length >= 3 && parts[0] == "Set" ? string.Join("_", parts.Skip(2)) : n;
        }

        /// <summary>Recordings/舞蹈/佈景_takeNN，NN 取資料夾裡下一個沒用過的號碼。</summary>
        private static string NextTakeFolder(string dance, string set, List<MVRecordingRunner.Job> planned)
        {
            string dir = $"{MVRecordingRunner.RecordingsRoot}/{dance}";
            int take = 1;
            while (Directory.Exists($"{dir}/{set}_take{take:00}") || planned.Any(j => j.folder == $"Recordings/{dance}/{set}_take{take:00}"))
                take++;
            return $"Recordings/{dance}/{set}_take{take:00}";
        }

        private static void Sync(List<bool> list, int count, int defaultOnUpTo)
        {
            while (list.Count < count) list.Add(defaultOnUpTo < 0 || list.Count <= defaultOnUpTo);
            while (list.Count > count) list.RemoveAt(list.Count - 1);
        }
    }

    /// <summary>
    /// 執行錄影批次：進入 Play → 套用佈景/舞蹈 → 用 RecorderController 同時錄多個鏡頭 → 播完離開 Play → 下一批。
    /// 狀態存在 SessionState，Play 模式切換時的 domain reload 不會中斷。
    /// </summary>
    [InitializeOnLoad]
    public static class MVRecordingRunner
    {
        private const string BatchKey = "LiveStock.MV.Recording.Batch";

        [Serializable]
        public sealed class Job
        {
            public int dance;
            public int set;
            public string folder;
            public List<int> shots = new List<int>();
            public List<string> shotNames = new List<string>();
        }

        [Serializable]
        public sealed class Batch
        {
            public List<Job> jobs = new List<Job>();
            public int total;
            public int width = 1920, height = 1080, fps = 30;
            public bool dancers = true, effects = true, audio = true;
            public float testSeconds;
        }

        public static string RecordingsRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Recordings")).Replace('\\', '/');
        public static bool Active => SessionState.GetBool(MVStudio.RecordingSessionKey, false);
        public static float Progress { get; private set; }

        private static RecorderController controller;
        private static double endTime;
        private static int armedFrame = -1;
        private static bool exiting;

        static MVRecordingRunner()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update += Tick;
        }

        public static Batch Load()
        {
            string json = SessionState.GetString(BatchKey, "");
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<Batch>(json);
        }

        private static void Save(Batch batch) => SessionState.SetString(BatchKey, JsonUtility.ToJson(batch));

        public static void Begin(Batch batch)
        {
            Save(batch);
            SessionState.SetBool(MVStudio.RecordingSessionKey, true);
            Debug.Log($"[MV] 開始錄影：{batch.total} 次播放");
            EditorApplication.EnterPlaymode();
        }

        public static void Abort(string reason)
        {
            StopController();
            SessionState.SetBool(MVStudio.RecordingSessionKey, false);
            SessionState.EraseString(BatchKey);
            Debug.Log("[MV] 錄影結束：" + reason);
            if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (!Active) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                armedFrame = -1;
                exiting = false;
                controller = null;
                Progress = 0f;
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                var batch = Load();
                if (batch == null || batch.jobs.Count == 0)
                {
                    Abort("全部完成，輸出在 " + RecordingsRoot);
                    return;
                }
                EditorApplication.delayCall += () => { if (Active && !EditorApplication.isPlaying) EditorApplication.EnterPlaymode(); };
            }
        }

        private static void Tick()
        {
            if (!Active || exiting || !EditorApplication.isPlaying || EditorApplication.isPaused) return;
            var studio = UnityEngine.Object.FindFirstObjectByType<MVStudio>();
            if (studio == null) { Abort("場景裡找不到 MVStudio"); return; }

            if (controller == null)
            {
                // 等 Start() 跑完幾個影格再開始
                if (armedFrame < 0) { armedFrame = Time.frameCount; return; }
                if (Time.frameCount < armedFrame + 3) return;
                StartJob(studio);
                return;
            }

            var director = studio.CurrentDirector;
            Progress = director != null && endTime > 0 ? (float)(director.time / endTime) : 0f;
            if (director == null || director.time >= endTime - 1e-4)
                FinishJob();
        }

        private static void StartJob(MVStudio studio)
        {
            var batch = Load();
            if (batch == null || batch.jobs.Count == 0) { Abort("沒有待錄的項目"); return; }
            var job = batch.jobs[0];

            studio.Apply(job.set, job.dance, batch.dancers, batch.effects);
            studio.SetResolution(batch.width, batch.height);

            var settings = ScriptableObject.CreateInstance<RecorderControllerSettings>();
            settings.SetRecordModeToManual();
            settings.FrameRatePlayback = FrameRatePlayback.Constant;
            settings.FrameRate = batch.fps;
            settings.CapFrameRate = true;

            bool first = true;
            foreach (int index in job.shots)
            {
                var shot = studio.shots[index];
                var movie = ScriptableObject.CreateInstance<MovieRecorderSettings>();
                movie.name = shot.name;
                movie.Enabled = true;
                movie.ImageInputSettings = new RenderTextureInputSettings { RenderTexture = shot.camera.targetTexture, FlipFinalOutput = false };
                movie.EncoderSettings = new CoreEncoderSettings
                {
                    Codec = CoreEncoderSettings.OutputCodec.MP4,
                    EncodingQuality = CoreEncoderSettings.VideoEncodingQuality.High,
                };
                movie.CaptureAudio = batch.audio && first;
                movie.FileNameGenerator.Root = OutputPath.Root.Project;
                movie.FileNameGenerator.Leaf = job.folder;
                movie.FileNameGenerator.FileName = shot.name;
                settings.AddRecorderSettings(movie);
                first = false;
            }

            controller = new RecorderController(settings);
            controller.PrepareRecording();
            if (!controller.StartRecording())
            {
                Abort("Recorder 無法開始（請看 Console）");
                return;
            }
            studio.Play();
            var director = studio.CurrentDirector;
            double length = director.duration;
            endTime = batch.testSeconds > 0 ? Math.Min(length, batch.testSeconds) : length;
            Debug.Log($"[MV] 錄影：{studio.dances[job.dance].name} / {studio.sets[job.set].name} / {string.Join("、", job.shotNames)} → {job.folder}（{endTime:0.0}s @ {batch.fps}fps）");
        }

        private static void FinishJob()
        {
            StopController();
            var batch = Load();
            if (batch != null && batch.jobs.Count > 0)
            {
                Debug.Log("[MV] 完成：" + batch.jobs[0].folder);
                batch.jobs.RemoveAt(0);
                Save(batch);
            }
            exiting = true;
            EditorApplication.ExitPlaymode();
        }

        private static void StopController()
        {
            if (controller == null) return;
            if (controller.IsRecording()) controller.StopRecording();
            controller = null;
        }
    }
}
