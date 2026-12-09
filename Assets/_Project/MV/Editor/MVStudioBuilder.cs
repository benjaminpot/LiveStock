using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiveStock.MotionRecording;
using Unity.Cinemachine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Timeline;
using UnityEngine.UI;

namespace LiveStock.MV.Editor
{
    /// <summary>
    /// 一鍵建立 MV 攝影棚：4 個佈景、8 個獨立鏡頭（各自輸出 RenderTexture）、伴舞羊、特效與每支舞的 Timeline。
    /// 錄影由「LiveStock/MV/MV 錄影工具」負責。重新執行會覆寫 MV 資料夾內產生的資產與場景（盡量保留 GUID）。
    /// </summary>
    public static class MVStudioBuilder
    {
        private const string Root = "Assets/_Project/MV";
        private const string RecordingsFolder = "Assets/_Project/Generated/SheepMotion/NewRecordings";
        private const string SourceSheep = "Assets/_Project/model/SK_Sheep_white_V6.prefab";
        private const string IdleFbx = "Assets/UrsaAnimation/LOW POLY CUBIC - Goat and Sheep Pack/Animation/Goat&Sheep/GoatSheep_Idle.fbx";
        private const string Cozy = "Assets/CozyFarmAssetPack/cozy farm/Prefabs/";
        private const string LowPoly = "Assets/LowPoly Environment Pack/Prefabs/";
        private const string Palmov = "Assets/Palmov Island/Low Poly Cartoon Mini Pack Free/Prefabs/";
        private const string NoisePresets = "Packages/com.unity.cinemachine/Presets/Noise/";
        private const string CloseUpLayerName = "MV_CloseUpFX";
        public const string ScenePath = Root + "/Scenes/MV_Studio.unity";
        private static readonly string[] Dances = { "dance1", "dance2" };
        /// <summary>錄製舞蹈時音樂的播放速度（0.75 = 放慢成 0.75 倍）。Timeline 會以 1/此值 的速度播放舞蹈，對上原速音樂。</summary>
        public const double RecordingMusicSpeed = 0.75;

        private static float S; // 羊的高度（公尺），所有擺位以此為單位
        private static AnimationClip idleClip;

        [MenuItem("LiveStock/MV/Build MV Studio")]
        private static void BuildFromMenu()
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) != null &&
                !EditorUtility.DisplayDialog("MV Studio", "MV_Studio 場景已存在，要重新產生並覆寫嗎？\n（場景內手動調整會遺失）", "覆寫", "取消"))
                return;
            Debug.Log(Build());
        }

        /// <summary>建立（或重建）整個 MV 攝影棚，回傳摘要。目前場景有未存檔變更時拒絕執行。</summary>
        public static string Build()
        {
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                    return "已取消：目前開啟的場景有未存檔變更，請先存檔。";

            foreach (var sub in new[] { "Animations", "Materials", "Meshes", "Prefabs", "RenderTextures", "Scenes", "Settings", "Textures", "Timelines" })
                EnsureFolder(Root + "/" + sub);
            int closeUpLayer = EnsureLayer(CloseUpLayerName);

            var log = new List<string>();
            var danceClips = Dances.ToDictionary(d => d, d => MergeDance(d, log));
            idleClip = AssetDatabase.LoadAllAssetsAtPath(IdleFbx).OfType<AnimationClip>().First(c => !c.name.StartsWith("__preview__"));
            var orbitClip = CreateOrbitClip();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // ---- 主角羊 ----
            var sheepPrefab = CreateSheepPrefab();
            var sheep = (GameObject)PrefabUtility.InstantiatePrefab(sheepPrefab);
            sheep.name = "MV_Sheep";
            sheep.transform.position = Vector3.zero; // 原 prefab 的 root 不在原點
            var head = sheep.transform.Find("HeadRig/Target");
            FaceSheepTowardsCamera(sheep, head);
            var bounds = MeasureSheep(sheep);
            S = Mathf.Max(bounds.size.y, 0.2f);
            log.Add($"羊尺寸 {bounds.size}（S={S:0.###}）");
            var dollyClip = CreateDollyClip(); // 需要 S，所以在量完羊之後
            var body = new GameObject("MV_LookTarget").transform;
            body.position = new Vector3(0f, bounds.center.y, bounds.center.z);

            var studioGo = new GameObject("MV_Studio");
            var studio = studioGo.AddComponent<MVStudio>();

            // ---- 佈景 ----
            var setsRoot = new GameObject("MV_Sets").transform;
            studio.sets.Add(BuildStageSet(setsRoot));
            studio.sets.Add(BuildFarmSet(setsRoot));
            studio.sets.Add(BuildDiscoSet(setsRoot, studio));
            studio.sets.Add(BuildMeadowSet(setsRoot));
            log.Add("佈景：" + string.Join("、", studio.sets.Select(s => s.name)));

            // ---- 伴舞羊 ----
            var dancersRoot = new GameObject("MV_BackupDancers").transform;
            var dancerSpots = new[] { new Vector3(-1.6f, 0f, -1.9f), new Vector3(1.6f, 0f, -1.9f), new Vector3(-3.0f, 0f, -2.9f), new Vector3(3.0f, 0f, -2.9f) };
            var dancers = new List<Animator>();
            for (int i = 0; i < dancerSpots.Length; i++)
            {
                var d = (GameObject)PrefabUtility.InstantiatePrefab(sheepPrefab, dancersRoot);
                d.name = "Dancer_" + (i + 1);
                d.transform.SetPositionAndRotation(dancerSpots[i] * S, sheep.transform.rotation);
                d.transform.localScale = Vector3.one * 0.85f;
                dancers.Add(d.GetComponent<Animator>());
            }
            studio.backupDancers = dancersRoot.gameObject;

            // ---- 特效 ----
            var fx = BuildEffects(sheep.transform, body);
            studio.effects = fx.root;

            // ---- 鏡頭 ----
            var shotRigs = BuildShots(studio, body, head != null ? head : body, sheep.transform, closeUpLayer, out var orbitAnimator, out var dollyAnimator);
            BuildMonitorWall(studio);
            BuildCloseUpDoF(closeUpLayer);

            // ---- Timeline ----
            var sheepAnimator = sheep.GetComponent<Animator>();
            foreach (var dance in Dances)
            {
                var director = BuildDirector(dance, danceClips[dance], orbitClip, dollyClip, sheepAnimator, dancers, orbitAnimator, dollyAnimator, fx, log);
                studio.dances.Add(new MVStudio.DanceEntry { name = dance, director = director });
            }

            studio.Apply(0, 0, true, true);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            log.Add($"鏡頭：{studio.shots.Count} 個（{string.Join("、", studio.shots.Select(s => s.name))}）");
            log.Add($"特效：{fx.items.Count} 種");
            log.Add("場景：" + ScenePath);
            return string.Join("\n", log);
        }

        // =====================================================================
        // Animation
        // =====================================================================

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
            SetLoop(merged, false);
            var result = SaveAsset(merged, $"{Root}/Animations/{dance}_full.anim");
            log.Add($"{dance}_full.anim：{result.length:0.0}s");
            return result;
        }

        /// <summary>環繞鏡頭的 Spinner 子物件每 12 秒轉一圈。</summary>
        private static AnimationClip CreateOrbitClip()
        {
            var clip = new AnimationClip { frameRate = 30 };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Spinner", typeof(Transform), "localEulerAnglesRaw.y"), AnimationCurve.Linear(0f, 0f, 12f, 360f));
            SetLoop(clip, true);
            return SaveAsset(clip, Root + "/Animations/MV_OrbitSpin.anim");
        }

        /// <summary>Dolly Zoom：鏡頭推近的同時拉廣角（10 秒一個來回）。</summary>
        private static AnimationClip CreateDollyClip()
        {
            var clip = new AnimationClip { frameRate = 30 };
            AnimationCurve PingPong(float a, float b)
            {
                var c = new AnimationCurve(new Keyframe(0f, a), new Keyframe(5f, b), new Keyframe(10f, a));
                for (int i = 0; i < c.length; i++) c.SmoothTangents(i, 0f);
                return c;
            }
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Mover", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Constant(0f, 10f, 0f));
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Mover", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0f, 10f, 0.55f * S));
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Mover", typeof(Transform), "m_LocalPosition.z"), PingPong(6.5f * S, 2.4f * S));
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Mover", typeof(CinemachineCamera), "Lens.FieldOfView"), PingPong(20f, 50f));
            SetLoop(clip, true);
            return SaveAsset(clip, Root + "/Animations/MV_DollyZoom.anim");
        }

        private static void SetLoop(AnimationClip clip, bool loop)
        {
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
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
            b.Encapsulate(new Vector3(b.center.x, 0f, b.center.z));
            return b;
        }

        // =====================================================================
        // Sets
        // =====================================================================

        private static MVStudio.SetEntry BuildStageSet(Transform parent)
        {
            var root = new GameObject("Set_1_Stage").transform;
            root.SetParent(parent);

            Ground(root, "Ground", Mat("MV_Ground", new Color(0.16f, 0.1f, 0.24f)), -0.21f * S);
            var stage = Prim(PrimitiveType.Cylinder, root, "Stage", new Vector3(0f, -0.1f * S, 0f), new Vector3(12f, 0.1f, 12f) * S);
            stage.GetComponent<Renderer>().sharedMaterial = Mat("MV_StageTop", new Color(1f, 0.93f, 0.85f));

            Ring(root, "Backdrop", 10f * S, 12f * S, 28, t => Color.Lerp(new Color(1f, 0.55f, 0.75f), new Color(0.35f, 0.3f, 0.85f), t), 0.25f);

            var glow = new[] { new Color(1f, 0.3f, 0.6f), new Color(0.2f, 0.9f, 1f), new Color(1f, 0.85f, 0.2f) };
            for (int i = 0; i < 18; i++)
            {
                float a = i / 18f * Mathf.PI * 2f;
                var lamp = Prim(PrimitiveType.Sphere, root, "StageLamp_" + i, new Vector3(Mathf.Cos(a), 0.06f, Mathf.Sin(a)) * 5.7f * S, Vector3.one * 0.3f * S);
                lamp.GetComponent<Renderer>().sharedMaterial = Mat("MV_Lamp_" + (i % 3), glow[i % 3], glow[i % 3] * 4f);
            }

            var key = Sun(root, "Key_Directional", Quaternion.Euler(45f, 200f, 0f), new Color(1f, 0.95f, 0.88f), 1.1f);
            Spot(root, "Rim_Pink", new Vector3(-4f, 5f, -4f) * S, new Color(1f, 0.35f, 0.7f), 6f, 45f, true);
            Spot(root, "Rim_Cyan", new Vector3(4f, 5f, -4f) * S, new Color(0.3f, 0.85f, 1f), 6f, 45f, true);
            Spot(root, "Front_Fill", new Vector3(0f, 4f, 6f) * S, Color.white, 3f, 45f, false);

            AddVolume(root, "Set_1_Stage", p =>
            {
                Bloom(p, 1.2f, 0.9f);
                ColorGrade(p, 0f, 10f, 15f);
                Vignette(p, 0.3f);
            });
            return new MVStudio.SetEntry
            {
                name = "舞台棚", root = root.gameObject, background = new Color(0.12f, 0.08f, 0.18f),
                ambientSky = new Color(0.55f, 0.5f, 0.7f), ambientEquator = new Color(0.45f, 0.35f, 0.45f), ambientGround = new Color(0.15f, 0.1f, 0.15f),
            };
        }

        private static MVStudio.SetEntry BuildFarmSet(Transform parent)
        {
            var root = new GameObject("Set_2_FarmSunset").transform;
            root.SetParent(parent);
            var rng = new System.Random(2);

            Ground(root, "Grass", Mat("MV_FarmGrass", new Color(0.42f, 0.55f, 0.22f)), 0f);
            var dirt = Prim(PrimitiveType.Cylinder, root, "DirtCircle", new Vector3(0f, 0.005f, 0f), new Vector3(6f * S, 0.005f, 6f * S));
            dirt.GetComponent<Renderer>().sharedMaterial = Mat("MV_FarmDirt", new Color(0.55f, 0.4f, 0.25f));

            Place(Cozy + "barnlvl2.prefab", root, new Vector3(-6.5f, 0f, -10f) * S, 25f, 1.8f);
            Place(Cozy + "haystackround.prefab", root, new Vector3(-2.8f, 0f, -7.5f) * S, 10f, 0.45f);
            Place(Cozy + "haystackround.prefab", root, new Vector3(4.2f, 0f, -7f) * S, -30f, 0.4f);
            Place(Cozy + "haystackcube.prefab", root, new Vector3(5.6f, 0f, -5.2f) * S, 15f, 0.5f);
            Place(Cozy + "cart.prefab", root, new Vector3(7.5f, 0f, -2f) * S, -60f, 0.45f);
            Place(Cozy + "barrel.prefab", root, new Vector3(-5.2f, 0f, -4.8f) * S, 0f, 0.8f);
            Place(Cozy + "bucketwooden.prefab", root, new Vector3(-4.6f, 0f, -5.4f) * S, 30f, 0.8f);
            Place(Cozy + "mailbox.prefab", root, new Vector3(6.5f, 0f, 3.5f) * S, -90f, 0.9f);
            Place(Cozy + "woodenbox.prefab", root, new Vector3(-6.8f, 0f, 1.5f) * S, 20f, 0.8f);

            // 半圈圍籬（羊的後方）
            float fenceR = 6.8f * S;
            int posts = Mathf.RoundToInt(fenceR * Mathf.PI * (200f / 180f) / 0.55f);
            for (int i = 0; i <= posts; i++)
            {
                float a = Mathf.Lerp(-190f, 10f, i / (float)posts) * Mathf.Deg2Rad;
                var pos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * fenceR;
                Place(Cozy + "fence_.prefab", root, pos, -a * Mathf.Rad2Deg + 90f, 1f);
            }
            for (int i = 0; i < 10; i++)
            {
                float a = Mathf.Lerp(-170f, -10f, i / 9f) * Mathf.Deg2Rad;
                var pos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (fenceR + 0.9f * S);
                Place(Cozy + (i % 2 == 0 ? "bushesgreen.prefab" : "flowerstack.prefab"), root, pos, (float)rng.NextDouble() * 360f, i % 2 == 0 ? 0.6f : 0.8f);
            }
            for (int i = 0; i < 9; i++)
            {
                float a = Mathf.Lerp(-200f, 20f, i / 8f) * Mathf.Deg2Rad;
                float r = (20f + (float)rng.NextDouble() * 8f) * S;
                Place(LowPoly + (i % 2 == 0 ? "Tree_1.prefab" : "Tree_2.prefab"), root, new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r, (float)rng.NextDouble() * 360f, 0.6f + (float)rng.NextDouble() * 0.3f);
            }

            var sun = Sun(root, "Sun_Low", Quaternion.Euler(12f, 20f, 0f), new Color(1f, 0.72f, 0.5f), 1.5f);
            Spot(root, "Front_Fill_Warm", new Vector3(1.5f, 3.5f, 6f) * S, new Color(1f, 0.88f, 0.8f), 4f, 45f, false);

            AddVolume(root, "Set_2_FarmSunset", p =>
            {
                Bloom(p, 1.0f, 0.95f);
                ColorGrade(p, 0.1f, 8f, 10f);
                var wb = p.Add<WhiteBalance>(true);
                wb.temperature.Override(20f);
                wb.tint.Override(5f);
                Vignette(p, 0.35f);
            });
            return new MVStudio.SetEntry
            {
                name = "農場黃昏", root = root.gameObject,
                skybox = Skybox("MV_Sky_Sunset", new Color(0.85f, 0.45f, 0.4f), 1.7f, 1.15f, new Color(0.35f, 0.25f, 0.25f)),
                background = new Color(0.9f, 0.55f, 0.4f),
                ambientSky = new Color(0.8f, 0.68f, 0.7f), ambientEquator = new Color(0.75f, 0.58f, 0.5f), ambientGround = new Color(0.25f, 0.2f, 0.15f),
                fog = true, fogColor = new Color(0.95f, 0.62f, 0.45f), fogDensity = 0.012f,
            };
        }

        private static MVStudio.SetEntry BuildDiscoSet(Transform parent, MVStudio studio)
        {
            var root = new GameObject("Set_3_Disco").transform;
            root.SetParent(parent);

            Ground(root, "BlackFloor", Mat("MV_DiscoBlack", new Color(0.03f, 0.03f, 0.05f), null, 0f, 0.8f), -0.02f * S);
            var tileMat = Mat("MV_DiscoTile", new Color(0.1f, 0.1f, 0.1f), UnityEngine.Color.black, 0f, 0.9f);
            var tiles = new List<Renderer>();
            const int grid = 9;
            float tile = 1.1f * S;
            for (int x = 0; x < grid; x++)
            for (int z = 0; z < grid; z++)
            {
                var pos = new Vector3((x - (grid - 1) * 0.5f) * tile, -0.025f * S, (z - (grid - 1) * 0.5f) * tile);
                var t = Prim(PrimitiveType.Cube, root, $"Tile_{x}_{z}", pos, new Vector3(tile * 0.94f, 0.05f * S, tile * 0.94f));
                var r = t.GetComponent<Renderer>();
                r.sharedMaterial = tileMat;
                tiles.Add(r);
            }

            Ring(root, "Wall", 10f * S, 7f * S, 28, _ => new Color(0.04f, 0.03f, 0.07f), 0f);
            var neon = new[] { new Color(1f, 0.2f, 0.7f), new Color(0.2f, 0.8f, 1f) };
            for (int i = 0; i < 12; i++)
            {
                float a = i / 12f * Mathf.PI * 2f;
                var pos = new Vector3(Mathf.Cos(a) * 9.7f * S, 3.5f * S, Mathf.Sin(a) * 9.7f * S);
                var strip = Prim(PrimitiveType.Cube, root, "Neon_" + i, pos, new Vector3(0.12f * S, 6f * S, 0.12f * S));
                strip.GetComponent<Renderer>().sharedMaterial = Mat("MV_Neon_" + (i % 2), neon[i % 2], neon[i % 2] * 5f);
            }

            var ball = Prim(PrimitiveType.Sphere, root, "MirrorBall", new Vector3(0f, 5f * S, -3.5f * S), Vector3.one * 1.1f * S); // 放後方，不擋俯視鏡頭
            ball.GetComponent<Renderer>().sharedMaterial = Mat("MV_MirrorBall", new Color(0.85f, 0.85f, 0.9f), new Color(0.15f, 0.15f, 0.2f), 1f, 0.95f);
            Prim(PrimitiveType.Cylinder, root, "MirrorBallCable", new Vector3(0f, 6.6f * S, -3.5f * S), new Vector3(0.02f, 1.2f, 0.02f) * S)
                .GetComponent<Renderer>().sharedMaterial = Mat("MV_DiscoBlack", new Color(0.03f, 0.03f, 0.05f), null, 0f, 0.8f);

            var sweepColors = new[] { new Color(1f, 0.25f, 0.7f), new Color(0.25f, 0.8f, 1f), new Color(1f, 0.9f, 0.3f), new Color(0.6f, 0.3f, 1f) };
            var sweeps = new List<Transform>();
            for (int i = 0; i < 4; i++)
            {
                float a = (45f + i * 90f) * Mathf.Deg2Rad;
                var l = Spot(root, "Sweep_" + i, new Vector3(Mathf.Cos(a) * 4f, 6f, Mathf.Sin(a) * 4f) * S, sweepColors[i], 18f, 28f, i == 0);
                sweeps.Add(l.transform);
            }
            Spot(root, "Key_Top", new Vector3(0f, 6f, 2.5f) * S, new Color(0.9f, 0.85f, 1f), 5f, 40f, true);
            Spot(root, "Front_Fill", new Vector3(0.8f, 2.2f, 5.5f) * S, new Color(1f, 0.85f, 0.95f), 4f, 35f, false);

            var beat = root.gameObject.AddComponent<MVBeatLights>();
            beat.studio = studio;
            beat.floorTiles = tiles.ToArray();
            beat.sweepLights = sweeps.ToArray();
            beat.mirrorBall = ball.transform;

            AddVolume(root, "Set_3_Disco", p =>
            {
                Bloom(p, 2.0f, 0.8f);
                ColorGrade(p, 0f, 20f, 30f);
                p.Add<ChromaticAberration>(true).intensity.Override(0.25f);
                var grain = p.Add<FilmGrain>(true);
                grain.type.Override(FilmGrainLookup.Medium1);
                grain.intensity.Override(0.25f);
                Vignette(p, 0.4f);
            });
            return new MVStudio.SetEntry
            {
                name = "迪斯可霓虹", root = root.gameObject, background = new Color(0.01f, 0.0f, 0.03f),
                ambientSky = new Color(0.22f, 0.15f, 0.32f), ambientEquator = new Color(0.16f, 0.1f, 0.22f), ambientGround = new Color(0.02f, 0.02f, 0.03f),
                fog = true, fogColor = new Color(0.08f, 0.03f, 0.12f), fogDensity = 0.02f,
            };
        }

        private static MVStudio.SetEntry BuildMeadowSet(Transform parent)
        {
            var root = new GameObject("Set_4_Meadow").transform;
            root.SetParent(parent);
            var rng = new System.Random(4);
            float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
            Vector3 Polar(float deg, float r) => new Vector3(Mathf.Cos(deg * Mathf.Deg2Rad), 0f, Mathf.Sin(deg * Mathf.Deg2Rad)) * r;

            Ground(root, "Meadow", Mat("MV_MeadowGrass", new Color(0.4f, 0.68f, 0.28f)), 0f, 20f);

            string[] mountains = { "Mounting_1.prefab", "Mounting_2.prefab", "Mounting_3.prefab" };
            for (int i = 0; i < 9; i++)
                Place(LowPoly + mountains[i % 3], root, Polar(i * 40f + Rand(-10f, 10f), Rand(55f, 70f) * S), Rand(0f, 360f), Rand(1.4f, 2.2f));

            string[] trees = { LowPoly + "Tree_1.prefab", LowPoly + "Tree_2.prefab", Palmov + "Trees/oval_tree.prefab", Palmov + "Trees/pine_tree.prefab" };
            for (int i = 0; i < 26; i++)
            {
                float deg = Rand(0f, 360f);
                if (deg > 50f && deg < 130f && i % 3 != 0) deg += 180f; // 前方（+Z）少一點，避免擋住正面鏡頭的背景
                bool lowPoly = i % 4 < 2;
                Place(trees[i % 4], root, Polar(deg, Rand(13f, 32f) * S), Rand(0f, 360f), lowPoly ? Rand(0.45f, 0.7f) : Rand(0.8f, 1.2f));
            }
            for (int i = 0; i < 12; i++)
                Place(LowPoly + "Rock_" + (i % 6 + 1) + ".prefab", root, Polar(Rand(0f, 360f), Rand(7f, 18f) * S), Rand(0f, 360f), Rand(0.3f, 0.6f));
            for (int i = 0; i < 14; i++)
                Place(LowPoly + "Bush_" + (i % 3 + 1) + ".prefab", root, Polar(Rand(0f, 360f), Rand(8f, 20f) * S), Rand(0f, 360f), Rand(0.35f, 0.6f));
            for (int i = 0; i < 70; i++)
                Place(LowPoly + "Grass_" + (i % 2 + 1) + ".prefab", root, Polar(Rand(0f, 360f), Rand(3.5f, 12f) * S), Rand(0f, 360f), Rand(0.8f, 1.4f));
            for (int i = 0; i < 18; i++)
                Place(Cozy + (i % 2 == 0 ? "flower.prefab" : "flowerstack.prefab"), root, Polar(Rand(0f, 360f), Rand(4f, 10f) * S), Rand(0f, 360f), Rand(0.4f, 0.6f));
            for (int i = 0; i < 8; i++)
            {
                var cloud = Place(Palmov + (i % 2 == 0 ? "Clouds/cloud_1.prefab" : "Clouds/cloud_2.prefab"), root, Polar(i * 45f + Rand(-15f, 15f), Rand(35f, 55f) * S), Rand(0f, 360f), Rand(1.5f, 2.5f));
                if (cloud != null) cloud.transform.position += Vector3.up * Rand(14f, 24f) * S;
            }

            var sun = Sun(root, "Sun", Quaternion.Euler(42f, 160f, 0f), new Color(1f, 0.96f, 0.88f), 1.3f);

            AddVolume(root, "Set_4_Meadow", p =>
            {
                Bloom(p, 0.6f, 1f);
                ColorGrade(p, 0.15f, 5f, 20f);
                Vignette(p, 0.2f);
            });
            return new MVStudio.SetEntry
            {
                name = "草原廣角", root = root.gameObject,
                skybox = Skybox("MV_Sky_Day", new Color(0.45f, 0.62f, 1f), 0.9f, 1.3f, new Color(0.4f, 0.45f, 0.35f)),
                background = new Color(0.55f, 0.75f, 1f),
                ambientSky = new Color(0.6f, 0.72f, 0.95f), ambientEquator = new Color(0.55f, 0.6f, 0.5f), ambientGround = new Color(0.25f, 0.3f, 0.18f),
                fog = true, fogColor = new Color(0.7f, 0.82f, 0.95f), fogDensity = 0.006f,
            };
        }

        // =====================================================================
        // Effects
        // =====================================================================

        private sealed class FxItem
        {
            public string name;
            public GameObject go;
            public uint seed;
            /// <summary>依舞蹈長度回傳 (開始, 長度) 秒。</summary>
            public System.Func<double, (double start, double length)[]> schedule;
        }

        private sealed class FxSet
        {
            public GameObject root;
            public List<FxItem> items = new List<FxItem>();
        }

        private static FxSet BuildEffects(Transform sheep, Transform body)
        {
            var set = new FxSet { root = new GameObject("MV_FX") };
            var parent = set.root.transform;
            var ground = new GameObject("FX_GroundPlane").transform; // 粒子碰撞平面（y=0）
            ground.SetParent(parent);
            var soft = SoftDotTexture();

            var appleGo = AssetDatabase.LoadAssetAtPath<GameObject>(Cozy + "apple.prefab");
            var appleMesh = appleGo.GetComponentInChildren<MeshFilter>().sharedMesh;
            var appleMat = appleGo.GetComponentInChildren<MeshRenderer>().sharedMaterial;

            // 1. 蘋果雨
            {
                var ps = NewParticles(parent, "FX_AppleRain", new Vector3(0f, 8f * S, 0f), 101);
                var main = ps.main;
                main.startLifetime = 5f; main.startSpeed = 0f; main.startSize = new ParticleSystem.MinMaxCurve(0.45f, 0.6f); // 蘋果模型原始約 0.36m
                main.gravityModifier = 1f; main.maxParticles = 600; Rotation3D(ref main);
                var em = ps.emission; em.rateOverTime = 18f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Box; shape.scale = new Vector3(12f * S, 0.1f, 12f * S);
                RandomSpin(ps, 180f);
                Collide(ps, ground, 0.45f, 0.2f, 0.5f);
                MeshRender(ps, appleMesh, appleMat);
                set.items.Add(new FxItem { name = "蘋果雨", go = ps.gameObject, seed = 101, schedule = L => new[] { (L * 0.25, 12.0), (L * 0.6, 12.0) } });
            }
            // 2. 巨大蘋果（砸在羊旁邊）
            {
                var ps = NewParticles(parent, "FX_GiantApple", new Vector3(-2.2f * S, 9f * S, -0.8f * S), 102); // 左後方，避開右側特寫鏡頭
                var main = ps.main;
                main.loop = false; main.duration = 6f; main.startLifetime = 6f; main.startSpeed = 0f; main.startSize = 3.5f; // 約 1.3m，比羊還大
                main.gravityModifier = 1f; main.maxParticles = 1; Rotation3D(ref main);
                var em = ps.emission; em.rateOverTime = 0f; em.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
                var shape = ps.shape; shape.enabled = false;
                Collide(ps, ground, 0.35f, 0.3f, 0.45f);
                MeshRender(ps, appleMesh, appleMat);
                set.items.Add(new FxItem { name = "巨大蘋果", go = ps.gameObject, seed = 102, schedule = L => new[] { (L * 0.25 + 9.0, 6.0) } });
            }
            // 3. 大便（從尾巴掉下來，在地上越堆越多）
            {
                var tail = sheep.GetComponentsInChildren<Transform>().FirstOrDefault(t => t.name == "Tail0_M_joint") ?? sheep;
                var ps = NewParticles(tail, "FX_PoopDrops", Vector3.zero, 103);
                ps.transform.localPosition = Vector3.zero;
                var main = ps.main;
                main.loop = false; main.duration = 3600f; main.startLifetime = 3600f; main.startSpeed = 0.3f;
                main.startSize = 0.05f; main.gravityModifier = 1f; main.maxParticles = 300;
                main.startRotation3D = true; main.startRotationY = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
                var em = ps.emission; em.rateOverTime = 0f;
                em.SetBursts(new[]
                {
                    new ParticleSystem.Burst(8f, 1, 1, 0, 16f),   // 每 16 秒一顆（cycleCount 0 = 無限重複）
                    new ParticleSystem.Burst(56.3f, 2, 2, 0, 64f), // 每 64 秒加碼連拉兩顆
                });
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Sphere; shape.radius = 0.02f;
                var sbs = ps.sizeBySpeed; sbs.enabled = true; sbs.separateAxes = true; sbs.range = new Vector2(0f, 3f);
                sbs.x = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.75f));
                sbs.y = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 1.5f));
                sbs.z = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.75f));
                Collide(ps, ground, 0.15f, 0.6f, 0.35f);
                MeshRender(ps, PoopMesh(), ParticleMat("MV_PoopParticle", UnityEngine.Color.white, null, 0, false, true));
                set.items.Add(new FxItem { name = "大便", go = ps.gameObject, seed = 103, schedule = L => new[] { (0.0, L) } });
            }
            // 4. 彩帶
            {
                var ps = NewParticles(parent, "FX_Confetti", new Vector3(0f, 6f * S, 0f), 104);
                var main = ps.main;
                main.startLifetime = 8f; main.startSpeed = new ParticleSystem.MinMaxCurve(0f, 1f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.07f * S, 0.14f * S); main.gravityModifier = 0.25f; main.maxParticles = 2000;
                main.startColor = RandomColors(new Color(1f, 0.3f, 0.5f), new Color(0.3f, 0.8f, 1f), new Color(1f, 0.9f, 0.2f), new Color(0.5f, 1f, 0.4f), new Color(0.8f, 0.4f, 1f));
                Rotation3D(ref main);
                var em = ps.emission; em.rateOverTime = 40f; em.SetBursts(new[] { new ParticleSystem.Burst(0f, 300) });
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Box; shape.scale = new Vector3(10f * S, 0.1f, 10f * S);
                RandomSpin(ps, 400f);
                var noise = ps.noise; noise.enabled = true; noise.strength = 0.6f; noise.frequency = 0.5f;
                Collide(ps, ground, 0f, 1f, 0.5f);
                MeshRender(ps, Resources.GetBuiltinResource<Mesh>("Quad.fbx"), ParticleMat("MV_Confetti", UnityEngine.Color.white, null, 0, true, false));
                set.items.Add(new FxItem { name = "彩帶", go = ps.gameObject, seed = 104, schedule = L => new[] { (0.0, 8.0), (L - 14.0, 14.0) } });
            }
            // 5. 煙火（舞台後方）
            {
                var ps = NewParticles(parent, "FX_Fireworks", new Vector3(0f, 0f, -7f * S), 105);
                var main = ps.main;
                main.startLifetime = new ParticleSystem.MinMaxCurve(1.1f, 1.5f); main.startSpeed = new ParticleSystem.MinMaxCurve(9f * S, 12f * S);
                main.startSize = 0.12f * S; main.gravityModifier = 0.5f; main.maxParticles = 50;
                main.startColor = new Color(1f, 0.9f, 0.7f);
                var em = ps.emission; em.rateOverTime = 1.2f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Cone; shape.angle = 12f; shape.radius = 4f * S;
                ps.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
                var trails = ps.trails; trails.enabled = true; trails.lifetime = 0.25f; trails.widthOverTrail = 0.4f;
                var r = ps.GetComponent<ParticleSystemRenderer>();
                var spark = ParticleMat("MV_SparkAdd", new Color(3f, 3f, 3f), soft, 2, false, false);
                r.sharedMaterial = spark; r.trailMaterial = spark;

                var burst = NewParticles(ps.transform, "Burst", Vector3.zero, 106);
                var bm = burst.main;
                bm.loop = false; bm.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 1.8f); bm.startSpeed = new ParticleSystem.MinMaxCurve(2.5f * S, 4.5f * S);
                bm.startSize = new ParticleSystem.MinMaxCurve(0.06f * S, 0.12f * S); bm.gravityModifier = 0.35f; bm.maxParticles = 3000;
                bm.startColor = RandomColors(new Color(1f, 0.3f, 0.5f), new Color(0.3f, 0.8f, 1f), new Color(1f, 0.85f, 0.2f), new Color(0.6f, 1f, 0.4f));
                var bem = burst.emission; bem.rateOverTime = 0f; bem.SetBursts(new[] { new ParticleSystem.Burst(0f, 150) });
                var bshape = burst.shape; bshape.shapeType = ParticleSystemShapeType.Sphere; bshape.radius = 0.05f;
                var col = burst.colorOverLifetime; col.enabled = true; col.color = FadeOut();
                burst.GetComponent<ParticleSystemRenderer>().sharedMaterial = spark;
                var sub = ps.subEmitters; sub.enabled = true; sub.AddSubEmitter(burst, ParticleSystemSubEmitterType.Death, ParticleSystemSubEmitterProperties.InheritColor);
                set.items.Add(new FxItem { name = "煙火", go = ps.gameObject, seed = 105, schedule = L => new[] { (L * 0.5, 15.0), (L - 15.0, 15.0) } });
            }
            // 6. 泡泡
            {
                var ps = NewParticles(parent, "FX_Bubbles", new Vector3(0f, 0.2f * S, 0f), 107);
                var main = ps.main;
                main.startLifetime = 6f; main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f * S, 0.6f * S);
                main.startSize = new ParticleSystem.MinMaxCurve(0.12f * S, 0.35f * S); main.gravityModifier = -0.02f; main.maxParticles = 300;
                main.startColor = new Color(0.75f, 0.95f, 1f, 0.55f);
                var em = ps.emission; em.rateOverTime = 15f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Donut; shape.radius = 3.5f * S; shape.donutRadius = 1.5f * S;
                ps.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
                var noise = ps.noise; noise.enabled = true; noise.strength = 0.3f; noise.frequency = 0.4f;
                var col = ps.colorOverLifetime; col.enabled = true; col.color = FadeInOut();
                ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = ParticleMat("MV_Bubble", UnityEngine.Color.white, soft, 1, false, false);
                set.items.Add(new FxItem { name = "泡泡", go = ps.gameObject, seed = 107, schedule = L => new[] { (L * 0.1, 20.0) } });
            }
            // 7. 落葉
            {
                var leafGo = AssetDatabase.LoadAssetAtPath<GameObject>(Cozy + "leaf.prefab");
                var ps = NewParticles(parent, "FX_Leaves", new Vector3(0f, 7f * S, 0f), 108);
                var main = ps.main;
                main.startLifetime = 10f; main.startSpeed = 0f; main.startSize = new ParticleSystem.MinMaxCurve(0.6f, 1.0f);
                main.gravityModifier = 0.12f; main.maxParticles = 400; Rotation3D(ref main);
                var em = ps.emission; em.rateOverTime = 14f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Box; shape.scale = new Vector3(12f * S, 0.1f, 12f * S);
                RandomSpin(ps, 120f);
                var noise = ps.noise; noise.enabled = true; noise.strength = 0.8f; noise.frequency = 0.3f;
                Collide(ps, ground, 0f, 1f, 0.3f);
                MeshRender(ps, leafGo.GetComponentInChildren<MeshFilter>().sharedMesh, leafGo.GetComponentInChildren<MeshRenderer>().sharedMaterial);
                set.items.Add(new FxItem { name = "落葉", go = ps.gameObject, seed = 108, schedule = L => new[] { (L * 0.35, 20.0) } });
            }
            // 8. 金幣
            {
                var ps = NewParticles(parent, "FX_Coins", new Vector3(0f, 7f * S, 0f), 109);
                var main = ps.main;
                main.startLifetime = 5f; main.startSpeed = 0f; main.startSize3D = true;
                main.startSizeX = 0.28f * S; main.startSizeY = 0.02f * S; main.startSizeZ = 0.28f * S;
                main.gravityModifier = 1f; main.maxParticles = 800; Rotation3D(ref main);
                var em = ps.emission; em.rateOverTime = 40f; em.SetBursts(new[] { new ParticleSystem.Burst(0f, 80) });
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Box; shape.scale = new Vector3(8f * S, 0.1f, 8f * S);
                RandomSpin(ps, 500f);
                Collide(ps, ground, 0.3f, 0.3f, 0.5f);
                MeshRender(ps, Resources.GetBuiltinResource<Mesh>("Cylinder.fbx"), Mat("MV_Gold", new Color(1f, 0.78f, 0.25f), new Color(0.3f, 0.2f, 0f), 1f, 0.8f));
                set.items.Add(new FxItem { name = "金幣", go = ps.gameObject, seed = 109, schedule = L => new[] { (L * 0.75, 8.0) } });
            }
            // 9. 舞台煙霧（貼地）
            {
                var ps = NewParticles(parent, "FX_StageSmoke", new Vector3(0f, 0.1f * S, 0f), 110);
                var main = ps.main;
                main.startLifetime = 10f; main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.2f);
                main.startSize = new ParticleSystem.MinMaxCurve(2f * S, 4f * S); main.maxParticles = 120; main.prewarm = true;
                main.startColor = new Color(0.85f, 0.8f, 0.95f, 0.22f);
                main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
                var em = ps.emission; em.rateOverTime = 6f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Donut; shape.radius = 4f * S; shape.donutRadius = 2.5f * S;
                ps.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
                var col = ps.colorOverLifetime; col.enabled = true; col.color = FadeInOut();
                var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f);
                ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = ParticleMat("MV_Smoke", UnityEngine.Color.white, soft, 1, false, false);
                set.items.Add(new FxItem { name = "舞台煙霧", go = ps.gameObject, seed = 110, schedule = L => new[] { (0.0, L) } });
            }
            // 10. 閃光（羊身邊）
            {
                var ps = NewParticles(parent, "FX_Sparkles", body.position, 111);
                var main = ps.main;
                main.startLifetime = new ParticleSystem.MinMaxCurve(0.6f, 1.4f); main.startSpeed = 0.1f;
                main.startSize = new ParticleSystem.MinMaxCurve(0.04f * S, 0.1f * S); main.maxParticles = 300;
                main.startColor = RandomColors(new Color(1f, 0.95f, 0.6f), new Color(0.7f, 0.9f, 1f), new Color(1f, 0.6f, 0.9f));
                var em = ps.emission; em.rateOverTime = 35f;
                var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Sphere; shape.radius = 1.1f * S;
                var size = ps.sizeOverLifetime; size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.3f, 1f), new Keyframe(1f, 0f)));
                ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = ParticleMat("MV_SparkleAdd", new Color(4f, 4f, 4f), soft, 2, false, false);
                set.items.Add(new FxItem { name = "閃光", go = ps.gameObject, seed = 111, schedule = L => new[] { (L * 0.4, 10.0), (L * 0.8, 10.0) } });
            }

            foreach (var item in set.items) item.go.SetActive(false); // 由 Timeline 的 Control Track 開關
            return set;
        }

        private static ParticleSystem NewParticles(Transform parent, string name, Vector3 position, uint seed)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.useAutoRandomSeed = false;
            ps.randomSeed = seed;
            var main = ps.main;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            var shape = ps.shape;
            shape.rotation = Vector3.zero;
            return ps;
        }

        private static void Rotation3D(ref ParticleSystem.MainModule main)
        {
            main.startRotation3D = true;
            var full = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startRotationX = full; main.startRotationY = full; main.startRotationZ = full;
        }

        private static void RandomSpin(ParticleSystem ps, float degPerSec)
        {
            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.separateAxes = true;
            float r = degPerSec * Mathf.Deg2Rad;
            rot.x = new ParticleSystem.MinMaxCurve(-r, r);
            rot.y = new ParticleSystem.MinMaxCurve(-r, r);
            rot.z = new ParticleSystem.MinMaxCurve(-r, r);
        }

        private static void Collide(ParticleSystem ps, Transform plane, float bounce, float dampen, float radiusScale)
        {
            var c = ps.collision;
            c.enabled = true;
            c.type = ParticleSystemCollisionType.Planes;
            c.SetPlane(0, plane);
            c.bounce = bounce;
            c.dampen = dampen;
            c.lifetimeLoss = 0f;
            c.radiusScale = radiusScale;
        }

        private static void MeshRender(ParticleSystem ps, Mesh mesh, Material mat)
        {
            var r = ps.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Mesh;
            r.mesh = mesh;
            r.sharedMaterial = mat;
            r.alignment = ParticleSystemRenderSpace.World;
            r.shadowCastingMode = ShadowCastingMode.On;
        }

        private static ParticleSystem.MinMaxGradient RandomColors(params Color[] colors)
        {
            var g = new Gradient { mode = GradientMode.Fixed };
            g.SetKeys(colors.Select((c, i) => new GradientColorKey(c, (i + 1f) / colors.Length)).ToArray(),
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return new ParticleSystem.MinMaxGradient(g) { mode = ParticleSystemGradientMode.RandomColor };
        }

        private static ParticleSystem.MinMaxGradient FadeOut()
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(UnityEngine.Color.white, 0f), new GradientColorKey(UnityEngine.Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.6f), new GradientAlphaKey(0f, 1f) });
            return new ParticleSystem.MinMaxGradient(g);
        }

        private static ParticleSystem.MinMaxGradient FadeInOut()
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(UnityEngine.Color.white, 0f), new GradientColorKey(UnityEngine.Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
            return new ParticleSystem.MinMaxGradient(g);
        }

        /// <summary>把遊戲裡的大便模型（身體＋眼白＋眼珠三塊）合成一個頂點色網格，給粒子用。</summary>
        private static Mesh PoopMesh()
        {
            var apple = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Game Objects/NetworkApple.prefab");
            var parts = apple.transform.Find("PoopVisual/poop").GetComponentsInChildren<MeshRenderer>(true);
            var combine = new List<CombineInstance>();
            var colored = new List<Mesh>();
            foreach (var r in parts)
            {
                var src = r.GetComponent<MeshFilter>().sharedMesh;
                var copy = Object.Instantiate(src);
                var mat = r.sharedMaterial;
                var c = mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor") : mat.color;
                copy.colors = Enumerable.Repeat(c, copy.vertexCount).ToArray();
                colored.Add(copy);
                combine.Add(new CombineInstance { mesh = copy, transform = r.transform.parent.localToWorldMatrix.inverse * r.transform.localToWorldMatrix });
            }
            var mesh = new Mesh { name = "MV_Poop", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.CombineMeshes(combine.ToArray(), true, true);
            mesh.RecalculateBounds();
            foreach (var m in colored) Object.DestroyImmediate(m);
            return SaveAsset(mesh, Root + "/Meshes/MV_Poop.asset");
        }

        // =====================================================================
        // Shots
        // =====================================================================

        private static List<GameObject> BuildShots(MVStudio studio, Transform body, Transform head, Transform sheep, int closeUpLayer,
            out Animator orbitAnimator, out Animator dollyAnimator)
        {
            var vcams = new GameObject("MV_VirtualCameras").transform;
            var outs = new GameObject("MV_ShotCameras").transform;
            var rigs = new List<GameObject>();

            var orbitPivot = new GameObject("CM_03_OrbitPivot");
            orbitPivot.transform.SetParent(vcams);
            orbitAnimator = orbitPivot.AddComponent<Animator>();
            var spinner = new GameObject("Spinner").transform;
            spinner.SetParent(orbitPivot.transform, false);

            var dollyRig = new GameObject("CM_06_DollyRig");
            dollyRig.transform.SetParent(vcams);
            dollyAnimator = dollyRig.AddComponent<Animator>();
            var mover = new GameObject("Mover").transform;
            mover.SetParent(dollyRig.transform, false);
            mover.localPosition = new Vector3(0f, 0.55f * S, 6.5f * S);

            var hoofGroup = new GameObject("MV_HoofTargets").AddComponent<CinemachineTargetGroup>();
            hoofGroup.transform.SetParent(vcams);
            foreach (var path in new[] { "ArmRig L/ArmMover/Target L", "ArmRig R/ArmMover/TargetR" })
            {
                var t = sheep.Find(path);
                if (t != null) hoofGroup.AddMember(t, 1f, 0.15f * S);
            }
            var crowdTarget = new GameObject("MV_CrowdTarget").transform;
            crowdTarget.SetParent(vcams);
            crowdTarget.position = new Vector3(0f, 0.5f * S, -1.4f * S);

            var defs = new (string name, Transform parent, Vector3 pos, Transform look, float fov, string noise, bool closeUp)[]
            {
                ("01_Wide", vcams, new Vector3(0f, 1.2f, 4.5f) * S, body, 40f, null, false),
                ("02_LowAngle", vcams, new Vector3(1.2f, 0.15f, 2.6f) * S, body, 50f, "Handheld_normal_mild", false),
                ("03_Orbit", spinner, new Vector3(0f, 1.2f, 6f) * S, body, 34f, null, false),
                ("04_FaceCloseUp", vcams, head.position + new Vector3(0.5f, 0.35f, 2.2f) * S, head, 26f, "Handheld_tele_mild", true),
                ("05_TopDown", vcams, new Vector3(0f, 6f, 0.8f) * S, body, 45f, null, false),
                ("06_DollyZoom", mover, mover.position, body, 20f, null, false),
                ("07_HoofCloseUp", vcams, new Vector3(0.8f, 0.45f, 2.4f) * S, hoofGroup.transform, 24f, "Handheld_tele_mild", true),
                ("08_Crowd", vcams, new Vector3(0f, 2.6f, 8.5f) * S, crowdTarget, 48f, null, false),
            };

            for (int i = 0; i < defs.Length; i++)
            {
                var d = defs[i];
                var channel = (OutputChannels)(1 << (i + 1));

                var vgo = d.parent == mover ? mover.gameObject : new GameObject("CM_" + d.name);
                if (vgo != mover.gameObject)
                {
                    vgo.transform.SetParent(d.parent, false);
                    vgo.transform.position = d.pos;
                }
                vgo.transform.LookAt(d.look);
                var vcam = vgo.AddComponent<CinemachineCamera>();
                vcam.LookAt = d.look;
                vcam.Lens.FieldOfView = d.fov;
                vcam.Lens.NearClipPlane = 0.01f * S;
                vcam.Lens.FarClipPlane = 300f * S;
                vcam.OutputChannel = channel;
                vgo.AddComponent<CinemachineRotationComposer>();
                if (d.noise != null)
                {
                    var perlin = vgo.AddComponent<CinemachineBasicMultiChannelPerlin>();
                    perlin.NoiseProfile = AssetDatabase.LoadAssetAtPath<NoiseSettings>(NoisePresets + d.noise + ".asset");
                    perlin.AmplitudeGain = 0.8f;
                }

                var cgo = new GameObject("Shot_" + d.name);
                cgo.transform.SetParent(outs);
                cgo.transform.SetPositionAndRotation(vgo.transform.position, vgo.transform.rotation);
                var cam = cgo.AddComponent<Camera>();
                cam.fieldOfView = d.fov;
                cam.nearClipPlane = 0.01f * S;
                cam.farClipPlane = 300f * S;
                var rt = SaveAsset(new RenderTexture(960, 540, 24, RenderTextureFormat.ARGB32), $"{Root}/RenderTextures/RT_{d.name}.renderTexture");
                cam.targetTexture = rt;
                var data = cgo.AddComponent<UniversalAdditionalCameraData>();
                data.renderPostProcessing = true;
                data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                data.antialiasingQuality = AntialiasingQuality.High;
                data.volumeLayerMask = d.closeUp ? (1 << 0) | (1 << closeUpLayer) : (1 << 0);
                var brain = cgo.AddComponent<CinemachineBrain>();
                brain.ChannelMask = channel;
                brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.Cut, 0f);

                studio.shots.Add(new MVStudio.ShotEntry { name = d.name, camera = cam });
                rigs.Add(vgo);
            }
            return rigs;
        }

        /// <summary>主畫面是「監看牆」：同時顯示所有鏡頭的 RenderTexture。錄影時不錄這個畫面。</summary>
        private static void BuildMonitorWall(MVStudio studio)
        {
            var camGo = new GameObject("Monitor Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.cullingMask = 0;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = UnityEngine.Color.black;
            cam.depth = 10;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = false;

            var canvasGo = new GameObject("MonitorWall", typeof(RectTransform));
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var gridGo = new GameObject("Grid", typeof(RectTransform));
            gridGo.transform.SetParent(canvasGo.transform, false);
            var rect = (RectTransform)gridGo.transform;
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero;
            var grid = gridGo.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(624, 351);
            grid.spacing = new Vector2(8, 8);
            grid.padding = new RectOffset(8, 8, 8, 8);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 3;
            grid.childAlignment = TextAnchor.MiddleCenter;

            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            foreach (var shot in studio.shots)
            {
                var cell = new GameObject(shot.name, typeof(RectTransform));
                cell.transform.SetParent(gridGo.transform, false);
                var img = cell.AddComponent<RawImage>();
                img.texture = shot.camera.targetTexture;
                shot.monitor = img;

                var label = new GameObject("Label", typeof(RectTransform));
                label.transform.SetParent(cell.transform, false);
                var lr = (RectTransform)label.transform;
                lr.anchorMin = new Vector2(0f, 1f); lr.anchorMax = new Vector2(1f, 1f); lr.pivot = new Vector2(0f, 1f);
                lr.sizeDelta = new Vector2(0f, 36f); lr.anchoredPosition = new Vector2(10f, -4f);
                var text = label.AddComponent<Text>();
                text.font = font; text.fontSize = 24; text.color = UnityEngine.Color.white; text.text = shot.name;
                label.AddComponent<Outline>().effectColor = UnityEngine.Color.black;
            }
        }

        private static void BuildCloseUpDoF(int layer)
        {
            var go = new GameObject("MV_CloseUpDoF") { layer = layer };
            var volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 50f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            var dof = profile.Add<DepthOfField>(true);
            dof.mode.Override(DepthOfFieldMode.Gaussian);
            dof.gaussianStart.Override(3.4f * S);
            dof.gaussianEnd.Override(9f * S);
            dof.gaussianMaxRadius.Override(1.2f);
            dof.highQualitySampling.Override(true);
            volume.sharedProfile = SaveProfile(profile, Root + "/Settings/MV_CloseUp_DoF.asset");
        }

        // =====================================================================
        // Timeline
        // =====================================================================

        private static PlayableDirector BuildDirector(string dance, AnimationClip danceClip, AnimationClip orbitClip, AnimationClip dollyClip,
            Animator sheep, List<Animator> dancers, Animator orbit, Animator dolly, FxSet fx, List<string> log)
        {
            string path = $"{Root}/Timelines/MV_{dance}.playable";
            AssetDatabase.DeleteAsset(path);
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, path);
            timeline.editorSettings.frameRate = 30;
            double length = danceClip.length * RecordingMusicSpeed; // 加速後的長度

            var go = new GameObject("MV_Director_" + dance);
            var director = go.AddComponent<PlayableDirector>();
            director.playableAsset = timeline;
            director.playOnAwake = false; // 由 MVStudio / 錄影工具啟動
            director.extrapolationMode = DirectorWrapMode.Hold;

            SheepTracks(timeline, director, "Sheep", sheep, danceClip, 0.0, length);
            float[] delays = { 0.15f, 0.15f, 0.3f, 0.3f };
            for (int i = 0; i < dancers.Count; i++)
                SheepTracks(timeline, director, "Dancer " + (i + 1), dancers[i], danceClip, delays[i % delays.Length], length);

            LoopTrack(timeline, director, "Orbit Camera Spin", orbit, orbitClip, length);
            LoopTrack(timeline, director, "Dolly Zoom", dolly, dollyClip, length);

            foreach (var item in fx.items)
            {
                var track = timeline.CreateTrack<ControlTrack>(null, "FX " + item.name);
                foreach (var (start, len) in item.schedule(length))
                {
                    double s = System.Math.Max(0.0, start);
                    double d = System.Math.Min(len, length - s);
                    if (d <= 0.05) continue;
                    var clip = track.CreateClip<ControlPlayableAsset>();
                    clip.start = s;
                    clip.duration = d;
                    clip.displayName = item.name;
                    var asset = (ControlPlayableAsset)clip.asset;
                    asset.sourceGameObject.exposedName = GUID.Generate().ToString();
                    director.SetReferenceValue(asset.sourceGameObject.exposedName, item.go);
                    asset.updateParticle = true;
                    asset.particleRandomSeed = item.seed;
                    asset.active = true;
                    asset.postPlayback = ActivationControlPlayable.PostPlaybackState.Revert;
                    asset.updateDirector = false;
                    asset.updateITimeControl = false;
                    asset.searchHierarchy = true;
                }
            }

            timeline.CreateTrack<AudioTrack>(null, "Music (拖入音樂)");
            EditorUtility.SetDirty(timeline);
            log.Add($"MV_{dance}.playable：{length:0.0}s");
            return director;
        }

        /// <summary>羊：底層 idle（身體）＋覆寫層舞蹈（頭與前腳 IK Target）。</summary>
        private static void SheepTracks(TimelineAsset timeline, PlayableDirector director, string name, Animator animator, AnimationClip dance, double delay, double length)
        {
            var baseTrack = timeline.CreateTrack<AnimationTrack>(null, name + " (idle)");
            baseTrack.trackOffset = TrackOffset.ApplySceneOffsets;
            Loop(baseTrack.CreateClip(idleClip), length);
            var danceTrack = timeline.CreateTrack<AnimationTrack>(baseTrack, name + " Dance");
            var clip = danceTrack.CreateClip(dance);
            clip.start = delay;
            clip.timeScale = 1.0 / RecordingMusicSpeed;
            clip.duration = length - delay;
            director.SetGenericBinding(baseTrack, animator);
        }

        private static void LoopTrack(TimelineAsset timeline, PlayableDirector director, string name, Animator animator, AnimationClip clip, double length)
        {
            var track = timeline.CreateTrack<AnimationTrack>(null, name);
            track.trackOffset = TrackOffset.ApplySceneOffsets;
            Loop(track.CreateClip(clip), length);
            director.SetGenericBinding(track, animator);
        }

        private static void Loop(TimelineClip clip, double length)
        {
            clip.start = 0;
            clip.duration = length;
            ((AnimationPlayableAsset)clip.asset).loop = AnimationPlayableAsset.LoopMode.On;
        }

        // =====================================================================
        // Scene helpers
        // =====================================================================

        private static GameObject Prim(PrimitiveType type, Transform parent, string name, Vector3 pos, Vector3 scale)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent);
            go.transform.position = pos;
            go.transform.localScale = scale;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        private static void Ground(Transform parent, string name, Material mat, float y, float size = 8f)
        {
            var g = Prim(PrimitiveType.Plane, parent, name, new Vector3(0f, y, 0f), Vector3.one * size * S);
            g.GetComponent<Renderer>().sharedMaterial = mat;
        }

        /// <summary>環形牆：t=0 在正後方（-Z），t=1 在正前方（+Z）。</summary>
        private static void Ring(Transform parent, string name, float radius, float height, int segments, System.Func<float, Color> color, float selfLight)
        {
            for (int i = 0; i < segments; i++)
            {
                float angle = i / (float)segments * Mathf.PI * 2f;
                float t = (Mathf.Sin(angle) + 1f) * 0.5f;
                var pos = new Vector3(Mathf.Cos(angle) * radius, height * 0.5f - 0.2f * S, Mathf.Sin(angle) * radius);
                var seg = Prim(PrimitiveType.Cube, parent, $"{name}_{i}", pos, new Vector3(2f * Mathf.PI * radius / segments * 1.05f, height, 0.2f * S));
                seg.transform.rotation = Quaternion.LookRotation(new Vector3(-pos.x, 0f, -pos.z));
                var c = color(t);
                var r = seg.GetComponent<Renderer>();
                r.sharedMaterial = Mat($"MV_{parent.name}_{name}_{i}", c, selfLight > 0f ? c * selfLight : (Color?)null);
                r.shadowCastingMode = ShadowCastingMode.Off; // 避免牆的影子蓋住舞台
            }
        }

        /// <summary>擺放 prefab，自動貼齊地面（y=0）。</summary>
        private static GameObject Place(string path, Transform parent, Vector3 pos, float yaw, float scale)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) { Debug.LogWarning("[MV] 找不到素材：" + path); return null; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
            go.transform.localScale = prefab.transform.localScale * scale;
            var renderers = go.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                float minY = renderers.Min(r => r.bounds.min.y);
                go.transform.position += Vector3.up * (pos.y - minY);
            }
            return go;
        }

        private static Light Sun(Transform parent, string name, Quaternion rotation, Color color, float intensity)
        {
            var l = new GameObject(name).AddComponent<Light>();
            l.transform.SetParent(parent);
            l.type = LightType.Directional;
            l.transform.rotation = rotation;
            l.color = color;
            l.intensity = intensity;
            l.shadows = LightShadows.Soft;
            return l;
        }

        private static Light Spot(Transform parent, string name, Vector3 pos, Color color, float intensity, float angle, bool shadows)
        {
            var l = new GameObject(name).AddComponent<Light>();
            l.transform.SetParent(parent);
            l.type = LightType.Spot;
            l.transform.position = pos;
            l.transform.LookAt(new Vector3(0f, 0.5f * S, 0f));
            l.color = color;
            l.intensity = intensity;
            l.range = 25f * S;
            l.spotAngle = angle;
            l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            return l;
        }

        private static void AddVolume(Transform parent, string name, System.Action<VolumeProfile> configure)
        {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
            configure(profile);
            var volume = new GameObject(name + "_Volume").AddComponent<Volume>();
            volume.transform.SetParent(parent);
            volume.isGlobal = true;
            volume.sharedProfile = SaveProfile(profile, $"{Root}/Settings/MV_{name}_Volume.asset");
        }

        private static void Bloom(VolumeProfile p, float intensity, float threshold)
        {
            var b = p.Add<Bloom>(true);
            b.intensity.Override(intensity);
            b.threshold.Override(threshold);
            b.scatter.Override(0.7f);
        }

        private static void ColorGrade(VolumeProfile p, float exposure, float contrast, float saturation)
        {
            var c = p.Add<ColorAdjustments>(true);
            c.postExposure.Override(exposure);
            c.contrast.Override(contrast);
            c.saturation.Override(saturation);
        }

        private static void Vignette(VolumeProfile p, float intensity)
        {
            var v = p.Add<Vignette>(true);
            v.intensity.Override(intensity);
            v.smoothness.Override(0.5f);
        }

        // =====================================================================
        // Asset helpers
        // =====================================================================

        private static Material Mat(string name, Color color, Color? emission = null, float metallic = 0f, float smoothness = 0.35f)
        {
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            if (emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            return SaveAsset(mat, $"{Root}/Materials/{name}.mat");
        }

        /// <summary>粒子材質。blend：0 不透明、1 半透明、2 加亮。</summary>
        private static Material ParticleMat(string name, Color color, Texture texture, int blend, bool doubleSided, bool lit)
        {
            var mat = new Material(Shader.Find(lit ? "Universal Render Pipeline/Particles/Lit" : "Universal Render Pipeline/Particles/Unlit"));
            mat.SetColor("_BaseColor", color);
            if (texture != null) mat.SetTexture("_BaseMap", texture);
            if (doubleSided) mat.SetFloat("_Cull", 0f);
            if (blend > 0)
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", blend == 2 ? 2f : 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", blend == 2 ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            return SaveAsset(mat, $"{Root}/Materials/{name}.mat");
        }

        private static Material Skybox(string name, Color skyTint, float thickness, float exposure, Color groundColor)
        {
            var mat = new Material(Shader.Find("Skybox/Procedural"));
            mat.SetColor("_SkyTint", skyTint);
            mat.SetFloat("_AtmosphereThickness", thickness);
            mat.SetFloat("_Exposure", exposure);
            mat.SetColor("_GroundColor", groundColor);
            mat.SetFloat("_SunSize", 0.05f);
            return SaveAsset(mat, $"{Root}/Materials/{name}.mat");
        }

        private static Texture2D SoftDotTexture()
        {
            string path = Root + "/Textures/MV_SoftDot.png";
            if (!File.Exists(path))
            {
                const int size = 128;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size * 0.5f, size * 0.5f)) / (size * 0.5f);
                    float a = Mathf.Clamp01(1f - d);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
                }
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.alphaIsTransparency = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.mipmapEnabled = true;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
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

        private static int EnsureLayer(string name)
        {
            int existing = LayerMask.NameToLayer(name);
            if (existing >= 0) return existing;
            var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tagManager.FindProperty("layers");
            for (int i = 8; i < layers.arraySize; i++)
            {
                var p = layers.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(p.stringValue)) continue;
                p.stringValue = name;
                tagManager.ApplyModifiedProperties();
                return i;
            }
            Debug.LogWarning("[MV] 沒有空的 Layer，特寫景深會套用到所有鏡頭。");
            return 0;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
