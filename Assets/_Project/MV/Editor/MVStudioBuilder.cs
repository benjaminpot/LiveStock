using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiveStock.MotionRecording;
using Unity.Cinemachine;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEditor.Recorder.Timeline;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Timeline;

namespace LiveStock.MV.Editor
{
    /// <summary>
    /// 一鍵建立 MV 攝影棚：合併舞蹈動畫、MV 羊 prefab、舞台場景、Cinemachine 鏡頭、Timeline 與 Recorder 軌。
    /// 重新執行會覆寫 MV 資料夾內產生的資產與場景（保留 GUID）。
    /// </summary>
    public static class MVStudioBuilder
    {
        private const string Root = "Assets/_Project/MV";
        private const string RecordingsFolder = "Assets/_Project/Generated/SheepMotion/NewRecordings";
        private const string SourceSheep = "Assets/_Project/model/SK_Sheep_white_V6.prefab";
        private const string IdleFbx = "Assets/UrsaAnimation/LOW POLY CUBIC - Goat and Sheep Pack/Animation/Goat&Sheep/GoatSheep_Idle.fbx";
        private const string ScenePath = Root + "/Scenes/MV_Studio.unity";
        private static readonly string[] Dances = { "dance1", "dance2" };

        private static readonly float[] CutPattern = { 4f, 2f, 4f, 2f, 3f, 3f, 2f, 4f };
        private static readonly int[] ShotPattern = { 0, 1, 2, 3, 0, 4, 2, 1 };

        [MenuItem("LiveStock/MV/Build MV Studio")]
        private static void BuildFromMenu()
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) != null &&
                !EditorUtility.DisplayDialog("MV Studio", "MV_Studio 場景已存在，要重新產生並覆寫嗎？", "覆寫", "取消"))
                return;
            Debug.Log(Build());
        }

        /// <summary>建立（或重建）整個 MV 攝影棚，回傳摘要。目前場景有未存檔變更時拒絕執行。</summary>
        public static string Build()
        {
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    return "已取消：目前開啟的場景有未存檔變更，請先存檔。";

            foreach (var sub in new[] { "Animations", "Materials", "Prefabs", "Scenes", "Settings", "Timelines" })
                EnsureFolder(Root + "/" + sub);

            var log = new List<string>();
            var danceClips = Dances.ToDictionary(d => d, d => MergeDance(d, log));
            var idle = AssetDatabase.LoadAllAssetsAtPath(IdleFbx).OfType<AnimationClip>()
                .First(c => !c.name.StartsWith("__preview__"));
            var orbitClip = CreateOrbitClip();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var sheepPrefab = CreateSheepPrefab();
            var sheep = (GameObject)PrefabUtility.InstantiatePrefab(sheepPrefab);
            sheep.name = "MV_Sheep";
            sheep.transform.position = Vector3.zero; // 原 prefab 的 root 不在原點
            var head = sheep.transform.Find("HeadRig/Target");
            FaceSheepTowardsCamera(sheep, head);
            var bounds = MeasureSheep(sheep);
            float s = Mathf.Max(bounds.size.y, 0.2f);
            log.Add($"羊尺寸 {bounds.size}（S={s:0.###}）");

            var lookTarget = new GameObject("MV_LookTarget").transform;
            lookTarget.position = new Vector3(0f, bounds.center.y, bounds.center.z);

            BuildStage(s);
            BuildLighting(s);
            BuildVolume();
            var brain = BuildMainCamera(s);
            var cams = BuildCameras(s, lookTarget, head != null ? head : lookTarget, out var orbitAnimator);

            var animator = sheep.GetComponent<Animator>();
            GameObject first = null;
            foreach (var dance in Dances)
            {
                var go = BuildDirector(dance, danceClips[dance], idle, orbitClip, animator, orbitAnimator, brain, cams, log);
                if (first == null) first = go; else go.SetActive(false);
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            log.Add("場景：" + ScenePath);
            return string.Join("\n", log);
        }

        // ---------- Animation ----------

        private static AnimationClip MergeDance(string dance, List<string> log)
        {
            var parts = new[] { "_head", "_hands" }
                .Select(p => AssetDatabase.LoadAssetAtPath<AnimationClip>($"{RecordingsFolder}/{dance}{p}.anim"))
                .Where(c => c != null).ToArray();
            var merged = new AnimationClip { frameRate = parts[0].frameRate };
            foreach (var src in parts)
            {
                var bindings = AnimationUtility.GetCurveBindings(src);
                AnimationUtility.SetEditorCurves(merged, bindings, bindings.Select(b => AnimationUtility.GetEditorCurve(src, b)).ToArray());
            }
            merged.EnsureQuaternionContinuity();
            var settings = AnimationUtility.GetAnimationClipSettings(merged);
            settings.loopTime = false;
            AnimationUtility.SetAnimationClipSettings(merged, settings);

            var result = SaveAsset(merged, $"{Root}/Animations/{dance}_full.anim");
            log.Add($"{dance}_full.anim：{result.length:0.0}s（合併 {parts.Length} 個片段）");
            return result;
        }

        /// <summary>讓環繞鏡頭的 Spinner 子物件每 12 秒轉一圈。</summary>
        private static AnimationClip CreateOrbitClip()
        {
            var clip = new AnimationClip { frameRate = 30 };
            var curve = AnimationCurve.Linear(0f, 0f, 12f, 360f);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Spinner", typeof(Transform), "localEulerAnglesRaw.y"), curve);
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return SaveAsset(clip, Root + "/Animations/MV_OrbitSpin.anim");
        }

        private static GameObject CreateSheepPrefab()
        {
            var src = AssetDatabase.LoadAssetAtPath<GameObject>(SourceSheep);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(src);
            var overlay = inst.GetComponent<SheepAnimationOverlay>();
            if (overlay != null) overlay.enabled = false; // Timeline 直接驅動 Animator
            var animator = inst.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var prefab = PrefabUtility.SaveAsPrefabAsset(inst, Root + "/Prefabs/MV_Sheep.prefab");
            Object.DestroyImmediate(inst);
            return prefab;
        }

        private static void FaceSheepTowardsCamera(GameObject sheep, Transform head)
        {
            if (head == null) return;
            var forward = Vector3.ProjectOnPlane(head.position - sheep.transform.position, Vector3.up);
            if (forward.sqrMagnitude < 1e-6f) return;
            sheep.transform.rotation = Quaternion.FromToRotation(forward.normalized, Vector3.forward) * sheep.transform.rotation;
        }

        private static Bounds MeasureSheep(GameObject sheep)
        {
            var points = new List<Vector3>();
            foreach (var smr in sheep.GetComponentsInChildren<SkinnedMeshRenderer>())
                points.AddRange(smr.bones.Where(b => b != null).Select(b => b.position));
            if (points.Count == 0)
                foreach (var r in sheep.GetComponentsInChildren<Renderer>())
                { points.Add(r.bounds.min); points.Add(r.bounds.max); }
            var b = new Bounds(points[0], Vector3.zero);
            foreach (var p in points) b.Encapsulate(p);
            b.Encapsulate(new Vector3(b.center.x, 0f, b.center.z)); // 從地面算起
            return b;
        }

        // ---------- Stage ----------

        private static void BuildStage(float s)
        {
            var parent = new GameObject("MV_Stage").transform;

            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.SetParent(parent);
            ground.transform.position = new Vector3(0f, -0.21f * s, 0f);
            ground.transform.localScale = Vector3.one * 8f * s;
            ground.GetComponent<Renderer>().sharedMaterial = Mat("MV_Ground", new Color(0.16f, 0.1f, 0.24f));

            var stage = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            stage.name = "Stage";
            stage.transform.SetParent(parent);
            stage.transform.position = new Vector3(0f, -0.1f * s, 0f);
            stage.transform.localScale = new Vector3(12f * s, 0.1f * s, 12f * s);
            stage.GetComponent<Renderer>().sharedMaterial = Mat("MV_StageTop", new Color(1f, 0.93f, 0.85f));

            // 環形背板（360°，環繞鏡頭也有背景）：後方粉、前方紫的漸層
            const int segments = 28;
            float radius = 10f * s, height = 8f * s;
            for (int i = 0; i < segments; i++)
            {
                float angle = i / (float)segments * Mathf.PI * 2f;
                float t = (Mathf.Sin(angle) + 1f) * 0.5f; // 正後方(-Z)=0，正前方(+Z)=1
                var seg = GameObject.CreatePrimitive(PrimitiveType.Cube);
                seg.name = "Backdrop_" + i;
                seg.transform.SetParent(parent);
                var pos = new Vector3(Mathf.Cos(angle) * radius, height * 0.5f - 0.2f * s, Mathf.Sin(angle) * radius);
                seg.transform.position = pos;
                seg.transform.rotation = Quaternion.LookRotation(new Vector3(-pos.x, 0f, -pos.z));
                seg.transform.localScale = new Vector3(2f * Mathf.PI * radius / segments * 1.05f, height, 0.2f * s);
                var color = Color.Lerp(new Color(1f, 0.55f, 0.75f), new Color(0.35f, 0.3f, 0.85f), t);
                var segRenderer = seg.GetComponent<Renderer>();
                segRenderer.sharedMaterial = Mat("MV_Backdrop_" + i, color, color * 0.25f); // 微自發光，背光面不會全黑
                segRenderer.shadowCastingMode = ShadowCastingMode.Off; // 避免牆的影子蓋住舞台
            }

            // 舞台邊緣的發光燈（配合 Bloom）
            var glow = new[] { new Color(1f, 0.3f, 0.6f), new Color(0.2f, 0.9f, 1f), new Color(1f, 0.85f, 0.2f) };
            const int lamps = 18;
            for (int i = 0; i < lamps; i++)
            {
                float a = i / (float)lamps * Mathf.PI * 2f;
                var lamp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                lamp.name = "StageLamp_" + i;
                lamp.transform.SetParent(parent);
                lamp.transform.position = new Vector3(Mathf.Cos(a) * 5.7f * s, 0.05f * s, Mathf.Sin(a) * 5.7f * s);
                lamp.transform.localScale = Vector3.one * 0.3f * s;
                Object.DestroyImmediate(lamp.GetComponent<Collider>());
                lamp.GetComponent<Renderer>().sharedMaterial = Mat("MV_Lamp_" + (i % glow.Length), glow[i % glow.Length], glow[i % glow.Length] * 4f);
            }
        }

        private static void BuildLighting(float s)
        {
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.5f, 0.7f);
            RenderSettings.ambientEquatorColor = new Color(0.45f, 0.35f, 0.45f);
            RenderSettings.ambientGroundColor = new Color(0.15f, 0.1f, 0.15f);
            RenderSettings.skybox = null;

            var parent = new GameObject("MV_Lights").transform;
            var key = new GameObject("Key_Directional").AddComponent<Light>();
            key.transform.SetParent(parent);
            key.type = LightType.Directional;
            key.color = new Color(1f, 0.95f, 0.88f);
            key.intensity = 1.1f;
            key.shadows = LightShadows.Soft;
            key.transform.rotation = Quaternion.Euler(45f, 200f, 0f);

            Spot(parent, "Rim_Pink", new Vector3(-4f, 5f, -4f) * s, new Color(1f, 0.35f, 0.7f), 6f, s);
            Spot(parent, "Rim_Cyan", new Vector3(4f, 5f, -4f) * s, new Color(0.3f, 0.85f, 1f), 6f, s);
            Spot(parent, "Front_Fill", new Vector3(0f, 4f, 6f) * s, Color.white, 3f, s);
        }

        private static void Spot(Transform parent, string name, Vector3 pos, Color color, float intensity, float s)
        {
            var l = new GameObject(name).AddComponent<Light>();
            l.transform.SetParent(parent);
            l.type = LightType.Spot;
            l.transform.position = pos;
            l.transform.LookAt(new Vector3(0f, 0.5f * s, 0f));
            l.color = color;
            l.intensity = intensity;
            l.range = 20f * s;
            l.spotAngle = 45f;
            l.shadows = LightShadows.Soft;
        }

        private static void BuildVolume()
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var bloom = profile.Add<Bloom>(true);
            bloom.intensity.Override(1.2f);
            bloom.threshold.Override(0.9f);
            bloom.scatter.Override(0.7f);
            profile.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
            var color = profile.Add<ColorAdjustments>(true);
            color.saturation.Override(15f);
            color.contrast.Override(10f);
            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.3f);
            vignette.smoothness.Override(0.5f);
            profile = SaveProfile(profile, Root + "/Settings/MV_Stage_Volume.asset");

            var volume = new GameObject("MV_GlobalVolume").AddComponent<Volume>();
            volume.isGlobal = true;
            volume.sharedProfile = profile;
        }

        // ---------- Cameras ----------

        private static CinemachineBrain BuildMainCamera(float s)
        {
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.08f, 0.18f);
            cam.nearClipPlane = 0.01f * s;
            cam.farClipPlane = 200f * s;
            go.AddComponent<AudioListener>();
            var data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            var brain = go.AddComponent<CinemachineBrain>();
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);
            go.transform.position = new Vector3(0f, 1.2f * s, 4.5f * s);
            go.transform.LookAt(new Vector3(0f, 0.45f * s, 0f)); // 編輯模式下也看得到羊
            return brain;
        }

        private static CinemachineCamera[] BuildCameras(float s, Transform body, Transform head, out Animator orbitAnimator)
        {
            var parent = new GameObject("MV_Cameras").transform;
            var wide = Cam(parent, "CM_01_Wide", new Vector3(0f, 1.2f, 4.5f) * s, body, 40f);
            var low = Cam(parent, "CM_02_LowAngle", new Vector3(1.2f, 0.15f, 2.6f) * s, body, 50f);

            var pivot = new GameObject("CM_03_OrbitPivot");
            pivot.transform.SetParent(parent);
            orbitAnimator = pivot.AddComponent<Animator>();
            var spinner = new GameObject("Spinner").transform;
            spinner.SetParent(pivot.transform, false);
            var orbit = Cam(spinner, "CM_03_Orbit", new Vector3(0f, 0.9f, 3.5f) * s, body, 40f);

            var close = Cam(parent, "CM_04_FaceCloseUp", head.position + new Vector3(0.5f, 0.35f, 2.2f) * s, head, 26f);
            var top = Cam(parent, "CM_05_TopDown", new Vector3(0f, 6f, 0.8f) * s, body, 45f);
            return new[] { wide, low, orbit, close, top };
        }

        private static CinemachineCamera Cam(Transform parent, string name, Vector3 worldPos, Transform lookAt, float fov)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.LookAt(lookAt);
            var cam = go.AddComponent<CinemachineCamera>();
            cam.LookAt = lookAt;
            cam.Lens.FieldOfView = fov;
            go.AddComponent<CinemachineRotationComposer>();
            return cam;
        }

        // ---------- Timeline ----------

        private static GameObject BuildDirector(string dance, AnimationClip danceClip, AnimationClip idle, AnimationClip orbitClip,
            Animator sheep, Animator orbit, CinemachineBrain brain, CinemachineCamera[] cams, List<string> log)
        {
            string path = $"{Root}/Timelines/MV_{dance}.playable";
            AssetDatabase.DeleteAsset(path);
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, path);
            timeline.editorSettings.frameRate = 30;
            double length = danceClip.length;

            var go = new GameObject("MV_Director_" + dance);
            var director = go.AddComponent<PlayableDirector>();
            director.playableAsset = timeline;
            director.playOnAwake = true;
            director.extrapolationMode = DirectorWrapMode.Hold;

            // 羊：底層 idle（身體）＋覆寫層舞蹈（頭與前腳 IK Target）
            var baseTrack = timeline.CreateTrack<AnimationTrack>(null, "Sheep Base (idle)");
            baseTrack.trackOffset = TrackOffset.ApplySceneOffsets;
            Loop(baseTrack.CreateClip(idle), length);
            var danceTrack = timeline.CreateTrack<AnimationTrack>(baseTrack, "Sheep Dance"); // 覆寫子軌
            var dc = danceTrack.CreateClip(danceClip);
            dc.start = 0;
            director.SetGenericBinding(baseTrack, sheep);

            var orbitTrack = timeline.CreateTrack<AnimationTrack>(null, "Orbit Camera Spin");
            orbitTrack.trackOffset = TrackOffset.ApplySceneOffsets;
            Loop(orbitTrack.CreateClip(orbitClip), length);
            director.SetGenericBinding(orbitTrack, orbit);

            var camTrack = timeline.CreateTrack<CinemachineTrack>(null, "Cameras");
            director.SetGenericBinding(camTrack, brain);
            double t = 0;
            int shots = 0;
            while (t < length - 0.01)
            {
                double d = System.Math.Min(CutPattern[shots % CutPattern.Length], length - t);
                var cam = cams[ShotPattern[shots % ShotPattern.Length]];
                var clip = camTrack.CreateClip<CinemachineShot>();
                clip.start = t;
                clip.duration = d;
                clip.displayName = cam.name;
                var shot = (CinemachineShot)clip.asset;
                shot.VirtualCamera.exposedName = GUID.Generate().ToString();
                director.SetReferenceValue(shot.VirtualCamera.exposedName, cam);
                t += d;
                shots++;
            }

            timeline.CreateTrack<AudioTrack>(null, "Music (拖入音樂)");

            var recTrack = timeline.CreateTrack<RecorderTrack>(null, "Recorder (取消靜音即錄影)");
            var recClip = recTrack.CreateClip<RecorderClip>();
            recClip.start = 0;
            recClip.duration = length;
            recClip.displayName = "Movie 1080p30";
            var movie = ScriptableObject.CreateInstance<MovieRecorderSettings>();
            movie.name = "MV Movie";
            movie.Enabled = true;
            movie.ImageInputSettings = new GameViewInputSettings { OutputWidth = 1920, OutputHeight = 1080 };
            movie.EncoderSettings = new CoreEncoderSettings
            {
                Codec = CoreEncoderSettings.OutputCodec.MP4,
                EncodingQuality = CoreEncoderSettings.VideoEncodingQuality.High
            };
            movie.CaptureAudio = true;
            movie.FrameRatePlayback = FrameRatePlayback.Constant;
            movie.FrameRate = 30f;
            movie.CapFrameRate = true;
            movie.FileNameGenerator.Root = OutputPath.Root.Project; // <專案>/Recordings/MV_dance1_001.mp4
            movie.FileNameGenerator.Leaf = "Recordings";
            movie.FileNameGenerator.FileName = $"MV_{dance}_<Take>";
            AssetDatabase.AddObjectToAsset(movie, timeline);
            ((RecorderClip)recClip.asset).settings = movie;
            recTrack.muted = true;

            EditorUtility.SetDirty(timeline);
            log.Add($"MV_{dance}.playable：{length:0.0}s，{shots} 個鏡頭切換");
            return go;
        }

        private static void Loop(TimelineClip clip, double length)
        {
            clip.start = 0;
            clip.duration = length;
            ((AnimationPlayableAsset)clip.asset).loop = AnimationPlayableAsset.LoopMode.On;
        }

        // ---------- Asset helpers ----------

        private static Material Mat(string name, Color color, Color? emission = null)
        {
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", 0.35f);
            if (emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            return SaveAsset(mat, $"{Root}/Materials/{name}.mat");
        }

        private static T SaveAsset<T>(T asset, string path) where T : Object
        {
            asset.name = Path.GetFileNameWithoutExtension(path);
            var existing = AssetDatabase.LoadAssetAtPath<T>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(asset, path);
                return asset;
            }
            EditorUtility.CopySerialized(asset, existing);
            EditorUtility.SetDirty(existing);
            return existing;
        }

        private static VolumeProfile SaveProfile(VolumeProfile profile, string path)
        {
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(profile, path);
            foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
            return profile;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'));
            AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\', '/'), Path.GetFileName(path));
        }
    }
}
