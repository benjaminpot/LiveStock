using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Asset configuration for head-down eating, fake apples and the escape gate guide.
/// Edits NetworkApple.prefab, creates materials/arrow assets, and builds AppleFeature_Test.unity from a copy of MainGame.
/// MainGame itself is never opened for editing. Run through the Unity CLI:
/// unity command run_script -- --file Tools/AppleFeatures/ConfigureAppleFeatures.cs --entry ConfigureAppleFeatures.Run
/// </summary>
public static class ConfigureAppleFeatures
{
    const string ArtFolder = "Assets/_Project/Art/Gameplay/AppleFeatures";
    const string ApplePrefab = "Assets/_Project/Prefabs/Game Objects/NetworkApple.prefab";
    const string ArrowPrefab = "Assets/_Project/Prefabs/UI/EscapeGateArrow.prefab";
    const string PoopModel = "Assets/_Project/model/poop.obj";
    const string MainGame = "Assets/_Project/Scenes/_flow test/MainGame.unity";
    const string TestScene = "Assets/_Project/Scenes/_flow test/AppleFeature_Test.unity";

    public static object Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new System.InvalidOperationException("Stop Play Mode first.");
        EnsureFolder(ArtFolder);
        EnsureFolder("Assets/_Project/Prefabs/UI");
        var barBack = Material("EatBarBack", "Universal Render Pipeline/Unlit", new Color(.08f, .08f, .08f));
        var barFill = Material("EatBarFill", "Universal Render Pipeline/Unlit", new Color(.35f, .9f, .25f));
        // Source body colour is linear (0.058, 0.018, 0); this is its sRGB equivalent.
        var poop = Material("PoopBody", "Universal Render Pipeline/Lit", new Color(.27f, .14f, 0f));
        var arrowMat = Material("EscapeArrow", "Universal Render Pipeline/Unlit", new Color(1f, .78f, .1f));
        var arrowMesh = ArrowMesh();
        var arrow = BuildArrowPrefab(arrowMesh, arrowMat);
        var apple = ConfigureApple(barBack, barFill, poop);
        var scene = BuildTestScene(arrow);
        AssetDatabase.SaveAssets();
        return new { apple, arrow = ArrowPrefab, scene };
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
    }

    static Material Material(string name, string shader, Color color)
    {
        string path = $"{ArtFolder}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find(shader));
            AssetDatabase.CreateAsset(material, path);
        }
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        material.color = color;
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>A flat extruded arrow pointing along +Z.</summary>
    static Mesh ArrowMesh()
    {
        string path = $"{ArtFolder}/EscapeArrowMesh.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (mesh == null) { mesh = new Mesh { name = "EscapeArrowMesh" }; AssetDatabase.CreateAsset(mesh, path); }
        var outline = new[] {
            new Vector2(-.035f, -.16f), new Vector2(.035f, -.16f), new Vector2(.035f, .04f), new Vector2(.09f, .04f),
            new Vector2(0f, .2f), new Vector2(-.09f, .04f), new Vector2(-.035f, .04f) };
        // Shaft quad (0,1,2,6) and head triangle (3,4,5) + inner (2,3,5,6) cover the concave outline.
        int[][] caps = { new[] { 0, 6, 2 }, new[] { 0, 2, 1 }, new[] { 6, 5, 3 }, new[] { 6, 3, 2 }, new[] { 5, 4, 3 } };
        const float half = .015f;
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        // Every face is emitted with both windings so culling never hides it; vertices are unshared for flat normals.
        void Face(Vector3 a, Vector3 b, Vector3 c)
        {
            int i = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c);
            vertices.Add(a); vertices.Add(c); vertices.Add(b);
            triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
            triangles.Add(i + 3); triangles.Add(i + 4); triangles.Add(i + 5);
        }
        Vector3 P(int index, float y) => new Vector3(outline[index].x, y, outline[index].y);
        foreach (var t in caps)
        {
            Face(P(t[0], half), P(t[1], half), P(t[2], half));
            Face(P(t[0], -half), P(t[2], -half), P(t[1], -half));
        }
        for (int i = 0; i < outline.Length; i++)
        {
            int j = (i + 1) % outline.Length;
            Face(P(i, half), P(i, -half), P(j, -half));
            Face(P(i, half), P(j, -half), P(j, half));
        }
        mesh.Clear();
        mesh.SetVertices(vertices);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        EditorUtility.SetDirty(mesh);
        return mesh;
    }

    static GameObject BuildArrowPrefab(Mesh mesh, Material material)
    {
        var root = new GameObject("EscapeGateArrow");
        try
        {
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var label = new GameObject("Distance");
            label.transform.SetParent(root.transform, false);
            label.transform.localPosition = new Vector3(0f, .09f, 0f);
            var text = label.AddComponent<TextMeshPro>();
            text.text = "0 m";
            text.alignment = TextAlignmentOptions.Center;
            text.rectTransform.sizeDelta = new Vector2(.4f, .1f);
            text.enableAutoSizing = true;
            text.fontSizeMin = .05f;
            text.fontSizeMax = 3f;
            text.color = new Color(1f, .9f, .4f);
            return PrefabUtility.SaveAsPrefabAsset(root, ArrowPrefab);
        }
        finally { Object.DestroyImmediate(root); }
    }

    static object ConfigureApple(Material barBack, Material barFill, Material poopMaterial)
    {
        var root = PrefabUtility.LoadPrefabContents(ApplePrefab);
        try
        {
            var fruit = root.GetComponent<FruitPickup>();
            foreach (var name in new[] { "PoopVisual", "EatProgress" })
            {
                var old = root.transform.Find(name);
                if (old != null) Object.DestroyImmediate(old.gameObject);
            }

            // poop.obj is converted from poop.glb (no glTF importer in this project). Its groups are
            // Object_0 = body, Object_1 = white parts, Object_2 = black parts; source width is about 6.45 m.
            var poop = new GameObject("PoopVisual");
            poop.transform.SetParent(root.transform, false);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(PoopModel), poop.transform);
            const float scale = .3f / 6.45f;
            model.transform.localScale = Vector3.one * scale;
            // Rest the model's lowest point (source y = -2.758) on the apple's bottom (local y = -0.2).
            model.transform.localPosition = new Vector3(0f, -.2f + 2.758f * scale, 0f);
            var colors = new Dictionary<string, Material> { { "Object_0", poopMaterial },
                { "Object_1", Material("PoopWhite", "Universal Render Pipeline/Lit", new Color(.95f, .95f, .95f)) },
                { "Object_2", Material("PoopBlack", "Universal Render Pipeline/Lit", new Color(.02f, .02f, .02f)) } };
            foreach (var part in model.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (colors.TryGetValue(part.name, out var material)) part.sharedMaterial = material;
                part.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            foreach (var collider in model.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
            poop.SetActive(false);

            var progress = new GameObject("EatProgress");
            progress.transform.SetParent(root.transform, false);
            var bar = new GameObject("Bar");
            bar.transform.SetParent(progress.transform, false);
            bar.transform.localPosition = new Vector3(0f, .45f, 0f);
            var back = Primitive(PrimitiveType.Quad, bar.transform, barBack);
            back.name = "Back";
            back.transform.localScale = new Vector3(.44f, .07f, 1f);
            var fill = Primitive(PrimitiveType.Quad, bar.transform, barFill);
            fill.name = "Fill";
            fill.transform.localPosition = new Vector3(0f, 0f, -.002f);
            fill.transform.localScale = new Vector3(.4f, .045f, 1f);
            bar.SetActive(false);
            var view = progress.AddComponent<AppleEatProgressView>();

            var viewSo = new SerializedObject(view);
            viewSo.FindProperty("apple").objectReferenceValue = fruit;
            viewSo.FindProperty("barRoot").objectReferenceValue = bar.transform;
            viewSo.FindProperty("fill").objectReferenceValue = fill.transform;
            viewSo.FindProperty("fillWidth").floatValue = .4f;
            viewSo.ApplyModifiedPropertiesWithoutUndo();
            var fruitSo = new SerializedObject(fruit);
            fruitSo.FindProperty("poopVisual").objectReferenceValue = poop;
            fruitSo.FindProperty("progressVisual").objectReferenceValue = progress;
            fruitSo.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(root, ApplePrefab);
            return new { poopModel = PoopModel, poopParts = model.GetComponentsInChildren<MeshRenderer>(true).Length, bar = "EatProgress/Bar" };
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    static GameObject Primitive(PrimitiveType type, Transform parent, Material material)
    {
        var go = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        var renderer = go.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return go;
    }

    static object BuildTestScene(GameObject arrowPrefab)
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(TestScene) == null && !AssetDatabase.CopyAsset(MainGame, TestScene))
            throw new System.InvalidOperationException("Could not copy MainGame for the test scene.");
        var scene = EditorSceneManager.OpenScene(TestScene, OpenSceneMode.Additive);
        try
        {
            var roots = scene.GetRootGameObjects();
            var setup = roots.SelectMany(r => r.GetComponentsInChildren<MapNetworkSetup>(true)).Single();
            var marker = setup.GetComponent<FlowSceneMarker>();
            var appleAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ApplePrefab).GetComponent<Fusion.NetworkObject>();

            // Five extra apples around the original three; three of all apples become fake each round.
            var so = new SerializedObject(setup);
            var list = so.FindProperty("sceneObjects");
            var existing = Enumerable.Range(0, list.arraySize).Select(i => list.GetArrayElementAtIndex(i))
                .Where(e => e.FindPropertyRelative("Prefab").objectReferenceValue == appleAsset).ToList();
            var extra = new[] { new Vector3(1.6f, 1.341f, 14.6f), new Vector3(-4.6f, 1.341f, 13.6f), new Vector3(2.4f, 1.341f, 16.2f),
                new Vector3(-2.2f, 1.341f, 12.6f), new Vector3(.6f, 1.341f, 17.2f) };
            int added = 0;
            if (existing.Count < 8)
                foreach (var position in extra)
                {
                    int index = list.arraySize;
                    list.InsertArrayElementAtIndex(index);
                    var element = list.GetArrayElementAtIndex(index);
                    element.FindPropertyRelative("Prefab").objectReferenceValue = appleAsset;
                    element.FindPropertyRelative("Offset").vector3Value = position;
                    added++;
                }
            so.FindProperty("fakeAppleCount").intValue = 3;
            so.ApplyModifiedPropertiesWithoutUndo();

            // Guide plus markers. Gate objects are used when the map contains them; otherwise two test markers.
            foreach (var old in roots.Where(r => r.name == "EscapeGateGuide_Test")) Object.DestroyImmediate(old);
            roots = scene.GetRootGameObjects();
            var guide = new GameObject("EscapeGateGuide_Test");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(guide, scene);
            var guideSo = new SerializedObject(guide.AddComponent<EscapeGateGuide>());
            guideSo.FindProperty("arrowPrefab").objectReferenceValue = arrowPrefab;
            guideSo.ApplyModifiedPropertiesWithoutUndo();
            var gates = roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                .Where(t => t.name.StartsWith("EscapeGate_EXIT")).ToList();
            var markerPositions = gates.Count > 0 ? gates.Select(g => g.position).ToList()
                : new List<Vector3> { marker.VRSpawnPoint.position + new Vector3(25f, 0f, 10f),
                                      marker.VRSpawnPoint.position + new Vector3(-20f, 0f, 30f) };
            for (int i = 0; i < markerPositions.Count; i++)
            {
                var point = new GameObject($"EscapeGateMarker_{i + 1}");
                point.transform.SetParent(guide.transform, false);
                point.transform.position = markerPositions[i];
                point.AddComponent<EscapeGateMarker>();
            }
            EditorSceneManager.SaveScene(scene);
            return new { path = TestScene, applesAdded = added, fakeAppleCount = 3, markers = markerPositions.Count,
                markersFromGates = gates.Count > 0 };
        }
        finally { EditorSceneManager.CloseScene(scene, true); }
    }
}
