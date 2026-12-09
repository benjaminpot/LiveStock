using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LiveStock.Skins.Editor
{
    /// <summary>
    /// 從 LOW POLY CUBIC Goat and Sheep Pack 產生羊外觀資料，並把換外觀元件裝到 NPC、玩家與本機羊身體 prefab。
    /// 重複執行是安全的：既有外觀 asset 的名稱／權重／可選設定會保留，只更新部件網格。
    /// </summary>
    public static class SheepSkinSetup
    {
        const string PackDir = "Assets/UrsaAnimation/LOW POLY CUBIC - Goat and Sheep Pack/Prefabs_URP/";
        const string SkinDir = "Assets/_Project/Skins";
        const string CatalogPath = SkinDir + "/Resources/" + SheepSkinCatalog.ResourcePath + ".asset";

        static readonly string[] NetworkPrefabs =
        {
            "Assets/_Project/Prefabs/Multiplayer/NPC_sheep_V6.prefab",
            "Assets/_Project/Prefabs/Multiplayer/NetworkVRSheep.prefab",
        };
        // Menu_VRClient 的 localVRRig：玩家自己看到（鏡子裡）的羊身體。
        const string LocalBodyPrefab = "Assets/_Project/model/VR_sheep_V6_1126.prefab";

        struct Source
        {
            public string Id, Prefab, DisplayName;
            public Color Color;
            public float NpcWeight;
        }

        // 順序就是外觀 index（網路與 PlayerPrefs 使用），新增外觀請加在最後。
        static readonly Source[] Sources =
        {
            new() { Id = "white", Prefab = "SK_Sheep_white", DisplayName = "白羊", Color = new Color(0.95f, 0.95f, 0.92f), NpcWeight = 55 },
            new() { Id = "cream", Prefab = "SK_Sheep_cream", DisplayName = "米色羊", Color = new Color(0.93f, 0.84f, 0.66f), NpcWeight = 25 },
            new() { Id = "dark", Prefab = "SK_Sheep_dark", DisplayName = "黑羊", Color = new Color(0.25f, 0.23f, 0.22f), NpcWeight = 12 },
            new() { Id = "goat_white", Prefab = "SK_Goat_white", DisplayName = "白山羊", Color = new Color(0.9f, 0.9f, 0.9f), NpcWeight = 4 },
            new() { Id = "goat_dark", Prefab = "SK_Goat_dark", DisplayName = "黑山羊", Color = new Color(0.35f, 0.27f, 0.22f), NpcWeight = 4 },
        };

        [MenuItem("Tools/LiveStock/Sheep Skins/Setup All", priority = 0)]
        public static void SetupAll()
        {
            var catalog = GenerateSkins();
            if (catalog == null) return;
            SetupPrefabs(catalog);
            if (EditorApplication.ExecuteMenuItem("Tools/Fusion/Rebuild Prefab Table") == false)
                Debug.LogWarning("[SheepSkinSetup] 無法執行 Tools/Fusion/Rebuild Prefab Table，請手動執行一次。");
            Debug.Log($"[SheepSkinSetup] 完成：{catalog.Count} 種外觀，最多 {catalog.MaxParts} 個部件。", catalog);
        }

        [MenuItem("Tools/LiveStock/Sheep Skins/Generate Skins Only", priority = 1)]
        public static SheepSkinCatalog GenerateSkins()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("請在 Edit Mode 執行。");
            EnsureFolder(SkinDir);
            EnsureFolder(SkinDir + "/Resources");

            var catalog = AssetDatabase.LoadAssetAtPath<SheepSkinCatalog>(CatalogPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<SheepSkinCatalog>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }
            var list = (catalog.Skins ?? Array.Empty<SheepSkin>()).Where(s => s != null).ToList();

            foreach (var source in Sources)
            {
                var skin = BuildSkin(source);
                if (skin == null) continue;
                if (!list.Contains(skin)) list.Add(skin);
            }
            catalog.Skins = list.ToArray();
            int white = catalog.IndexOf("white");
            catalog.DefaultIndex = white >= 0 ? white : 0;
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            return catalog;
        }

        static SheepSkin BuildSkin(Source source)
        {
            string prefabPath = PackDir + source.Prefab + ".prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null)
            {
                Debug.LogError($"[SheepSkinSetup] 找不到 {prefabPath}");
                return null;
            }

            string skinPath = $"{SkinDir}/SheepSkin_{source.Id}.asset";
            var skin = AssetDatabase.LoadAssetAtPath<SheepSkin>(skinPath);
            if (skin == null)
            {
                skin = ScriptableObject.CreateInstance<SheepSkin>();
                skin.Id = source.Id;
                skin.DisplayName = source.DisplayName;
                skin.SwatchColor = source.Color;
                skin.NpcWeight = source.NpcWeight;
                skin.PlayerSelectable = true;
                AssetDatabase.CreateAsset(skin, skinPath);
            }

            var existing = AssetDatabase.LoadAllAssetsAtPath(skinPath).OfType<Mesh>().ToDictionary(m => m.name);
            var transforms = prefab.GetComponentsInChildren<Transform>(true);
            var parts = new List<SheepSkin.Part>();
            var keep = new HashSet<string>();
            foreach (var renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.sharedMesh == null || !SheepSkinApplier.IsBodyRenderer(renderer)) continue;
                var part = new SheepSkin.Part
                {
                    Mesh = renderer.sharedMesh,
                    Bones = renderer.bones.Select(b => b.name).ToArray(),
                    RootBone = renderer.rootBone != null ? renderer.rootBone.name : renderer.bones[0].name,
                    LocalBounds = renderer.localBounds,
                };
                if (TryBuildStretch(renderer, transforms, skinPath, existing, out var stretched, out var childName))
                {
                    keep.Add(stretched.name);
                    part.Mesh = stretched;
                    part.Bones = new[] { renderer.bones[0].name, childName };
                    part.RootBone = renderer.bones[0].name;
                    part.Stretch = true;
                    var bounds = renderer.localBounds;
                    bounds.Expand(bounds.size); // 伸長後的範圍；Stretch 部件另有 updateWhenOffscreen。
                    part.LocalBounds = bounds;
                }
                parts.Add(part);
            }
            // 刪掉上次產生、這次不需要的前腳網格。
            foreach (var stale in existing.Values.Where(m => !keep.Contains(m.name)))
            {
                AssetDatabase.RemoveObjectFromAsset(stale);
                UnityEngine.Object.DestroyImmediate(stale, true);
            }

            skin.Parts = parts.OrderBy(p => p.Bones[0], StringComparer.Ordinal).ThenBy(p => p.Mesh.name, StringComparer.Ordinal).ToArray();
            EditorUtility.SetDirty(skin);
            Debug.Log($"[SheepSkinSetup] {source.Id}: {parts.Count} 個部件（{parts.Count(p => p.Stretch)} 個可伸長前腳）。", skin);
            return skin;
        }

        /// <summary>
        /// 與 SheepToesRigSetup 相同的前腳伸長蒙皮：單骨頭的 HipFront_/KneeFront_ 部件，
        /// 依頂點沿骨段的位置分配到父骨與子骨，讓 StretchToTargetConstraint 拉長時網格跟著伸長。
        /// </summary>
        static bool TryBuildStretch(SkinnedMeshRenderer renderer, Transform[] transforms, string skinPath,
            Dictionary<string, Mesh> existing, out Mesh result, out string childName)
        {
            result = null;
            childName = null;
            var source = renderer.sharedMesh;
            var weights = source.boneWeights;
            if (weights.Length == 0 || renderer.bones.Length != 1 || weights.Any(x => x.weight0 < 0.999f)) return false;
            var parent = renderer.bones[0];
            if (!(parent.name.StartsWith("HipFront_") || parent.name.StartsWith("KneeFront_"))) return false;
            childName = parent.name.StartsWith("HipFront_") ? parent.name.Replace("HipFront_", "KneeFront_")
                : parent.name.Replace("KneeFront_", "AnkleFront_");
            string child = childName;
            if (!transforms.Any(t => t.name == child)) return false;

            var imported = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(source));
            if (imported == null) return false;
            var importedBones = imported.GetComponentsInChildren<Transform>(true);
            var bindParent = importedBones.FirstOrDefault(x => x.name == parent.name);
            var bindChild = importedBones.FirstOrDefault(x => x.name == child);
            if (bindParent == null || bindChild == null) return false;

            Matrix4x4 childToParent = bindParent.worldToLocalMatrix * bindChild.localToWorldMatrix;
            Vector3 segment = childToParent.MultiplyPoint3x4(Vector3.zero);
            var bind = source.bindposes[0];
            var vertices = source.vertices;
            for (int i = 0; i < weights.Length; i++)
            {
                float blend = Mathf.Clamp01(Vector3.Dot(bind.MultiplyPoint3x4(vertices[i]), segment) / segment.sqrMagnitude);
                weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 - blend, boneIndex1 = 1, weight1 = blend };
            }
            var generated = UnityEngine.Object.Instantiate(source);
            generated.name = renderer.name + "_FrontStretch";
            generated.bindposes = new[] { bind, childToParent.inverse * bind };
            generated.boneWeights = weights;

            if (existing.TryGetValue(generated.name, out var target))
            {
                // 保留原本的 sub-asset（fileID 不變），只更新內容。
                EditorUtility.CopySerialized(generated, target);
                target.name = generated.name;
                UnityEngine.Object.DestroyImmediate(generated);
                result = target;
            }
            else
            {
                AssetDatabase.AddObjectToAsset(generated, skinPath);
                existing[generated.name] = generated;
                result = generated;
            }
            EditorUtility.SetDirty(result);
            return true;
        }

        [MenuItem("Tools/LiveStock/Sheep Skins/Setup Prefabs Only", priority = 2)]
        static void SetupPrefabsMenu()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<SheepSkinCatalog>(CatalogPath);
            if (catalog == null) { Debug.LogError("[SheepSkinSetup] 請先執行 Generate Skins。"); return; }
            SetupPrefabs(catalog);
        }

        static void SetupPrefabs(SheepSkinCatalog catalog)
        {
            int maxParts = catalog.MaxParts;
            foreach (var path in NetworkPrefabs)
                EditPrefab(path, root =>
                {
                    var applier = GetOrAdd<SheepSkinApplier>(root);
                    PrepareSlots(applier, maxParts, false);
                    GetOrAdd<SheepSkinSync>(root);
                });

            EditPrefab(LocalBodyPrefab, root =>
            {
                var body = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).FirstOrDefault(SheepSkinApplier.IsBodyRenderer);
                if (body == null) throw new InvalidOperationException("找不到羊身體的 SkinnedMeshRenderer。");
                // 羊的根物件 = 骨架最上層 *_joint 的父物件。
                var top = body.bones[0];
                while (top.parent != null && top.parent.name.EndsWith("_joint")) top = top.parent;
                var sheepRoot = top.parent != null ? top.parent.gameObject : root;
                var applier = GetOrAdd<SheepSkinApplier>(sheepRoot);
                PrepareSlots(applier, maxParts, true);
            });
            AssetDatabase.SaveAssets();
        }

        static void PrepareSlots(SheepSkinApplier applier, int maxParts, bool followLocalChoice)
        {
            var so = new SerializedObject(applier);
            so.FindProperty("slots").ClearArray();
            so.FindProperty("followLocalChoice").boolValue = followLocalChoice;
            so.ApplyModifiedPropertiesWithoutUndo();
            applier.EnsureSlots();
            applier.EnsureSpareSlots(maxParts);
            EditorUtility.SetDirty(applier);
            Debug.Log($"[SheepSkinSetup] {applier.name}: {applier.Slots.Count} 個部件槽。", applier);
        }

        static void EditPrefab(string path, Action<GameObject> edit)
        {
            if (AssetDatabase.LoadMainAssetAtPath(path) == null)
            {
                Debug.LogError($"[SheepSkinSetup] 找不到 prefab：{path}");
                return;
            }
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                edit(root);
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        static T GetOrAdd<T>(GameObject go) where T : Component =>
            go.TryGetComponent<T>(out var component) ? component : go.AddComponent<T>();

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            int slash = path.LastIndexOf('/');
            EnsureFolder(path.Substring(0, slash));
            AssetDatabase.CreateFolder(path.Substring(0, slash), path.Substring(slash + 1));
        }
    }
}
