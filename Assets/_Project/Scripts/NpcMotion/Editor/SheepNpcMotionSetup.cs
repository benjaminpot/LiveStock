using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LiveStock.Multiplayer;
using LiveStock.MotionRecording;
using UnityEditor;
using UnityEngine;

namespace LiveStock.NpcMotion.Editor
{
    /// <summary>一次性設定工具：建立動畫庫、把新的分組動畫系統套用到 NPC 羊 prefab。</summary>
    public static class SheepNpcMotionSetup
    {
        private const string RecordingsFolder = "Assets/_Project/Generated/SheepMotion/NewRecordings";
        private const string LibraryPath = "Assets/_Project/Generated/SheepMotion/SheepMotionLibrary.asset";
        private const string NpcPrefabPath = "Assets/_Project/Prefabs/Multiplayer/NPC_sheep_V6.prefab";

        [MenuItem("LiveStock/NPC 羊動畫/1. 建立動畫庫（依 NewRecordings 檔名分組）")]
        public static void CreateLibrary()
        {
            var existing = AssetDatabase.LoadAssetAtPath<SheepMotionLibrary>(LibraryPath);
            if (existing != null &&
                !EditorUtility.DisplayDialog("動畫庫已存在", $"{LibraryPath} 已存在，要用 NewRecordings 的檔名重新分組並覆蓋嗎？", "覆蓋", "取消"))
            {
                Selection.activeObject = existing;
                return;
            }

            var library = existing != null ? existing : ScriptableObject.CreateInstance<SheepMotionLibrary>();
            library.groups = BuildGroupsFromFileNames();
            if (existing == null) AssetDatabase.CreateAsset(library, LibraryPath);
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();
            Selection.activeObject = library;
            Debug.Log($"已建立動畫庫，共 {library.groups.Count} 組：{string.Join("、", library.groups.Select(g => g.name))}。請檢查分組後再執行步驟 2。", library);
        }

        [MenuItem("LiveStock/NPC 羊動畫/2. 套用到 NPC_sheep_V6 prefab")]
        public static void ApplyToNpcPrefab()
        {
            var library = AssetDatabase.LoadAssetAtPath<SheepMotionLibrary>(LibraryPath);
            if (library == null)
            {
                EditorUtility.DisplayDialog("缺少動畫庫", "請先執行「1. 建立動畫庫」。", "好");
                return;
            }

            GameObject root = PrefabUtility.LoadPrefabContents(NpcPrefabPath);
            try
            {
                var player = root.GetComponent<SheepNpcMotionPlayer>();
                if (player == null) player = root.AddComponent<SheepNpcMotionPlayer>();
                var director = root.GetComponent<SheepRandomMotionDirector>();
                if (director == null) director = root.AddComponent<SheepRandomMotionDirector>();
                SetReference(player, "library", library);
                SetReference(director, "player", player);

                // 舊的錄檔播放器也會寫入 IK Target，必須停用；保留元件方便需要時切回。
                foreach (var old in root.GetComponentsInChildren<VRRecordingTargetPlayer>(true)) old.enabled = false;
                foreach (var old in root.GetComponentsInChildren<AnimalMotionController>(true)) old.enabled = false;

                // 改用動畫編號同步後，不再每個 tick 傳送三個 Target 的姿態。
                var targetPose = root.GetComponent<NetworkTargetPose>();
                if (targetPose != null) SetBool(targetPose, "captureOnServer", false);

                var gate = root.GetComponent<NetworkNpcAuthorityGate>();
                if (gate != null)
                {
                    SetReference(gate, "sheepMotion", player);
                    SetReference(gate, "motionDirector", director);
                }

                if (!SheepNpcMotionPlayer.EditorPrepare(player))
                    throw new InvalidOperationException("建立 Animator 失敗，prefab 未儲存。");

                PrefabUtility.SaveAsPrefabAsset(root, NpcPrefabPath);
                Debug.Log("已套用 NPC 羊分組動畫到 " + NpcPrefabPath, AssetDatabase.LoadAssetAtPath<GameObject>(NpcPrefabPath));
            }
            catch (Exception exception)
            {
                Debug.LogError("套用 NPC 羊動畫失敗：" + exception.Message);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        /// <summary>
        /// 依檔名分組：random_walk_a_head → walk 組的頭部。
        /// 去掉 random_ 前綴，以及結尾的 _a、_1、" 1" 等版本後綴；test 開頭的測試檔略過。
        /// </summary>
        private static List<SheepMotionLibrary.Group> BuildGroupsFromFileNames()
        {
            var groups = new List<SheepMotionLibrary.Group>();
            var paths = AssetDatabase.FindAssets("t:AnimationClip", new[] { RecordingsFolder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

            foreach (string path in paths)
            {
                string fileName = Path.GetFileNameWithoutExtension(path);
                if (fileName.StartsWith("test", StringComparison.OrdinalIgnoreCase)) continue;

                bool isHead = fileName.EndsWith("_head", StringComparison.OrdinalIgnoreCase);
                bool isHands = fileName.EndsWith("_hands", StringComparison.OrdinalIgnoreCase);
                if (!isHead && !isHands) continue;

                string take = fileName.Substring(0, fileName.LastIndexOf('_'));
                string groupName = Regex.Replace(take, "^random_", "", RegexOptions.IgnoreCase);
                groupName = Regex.Replace(groupName, @"([ _]\d+|_a)+$", "", RegexOptions.IgnoreCase);
                if (string.IsNullOrWhiteSpace(groupName)) groupName = take;

                var group = groups.FirstOrDefault(g => string.Equals(g.name, groupName, StringComparison.OrdinalIgnoreCase));
                if (group == null)
                {
                    group = new SheepMotionLibrary.Group { name = groupName };
                    groups.Add(group);
                }

                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                var list = isHead ? group.headClips : group.handClips;
                if (clip != null && !list.Contains(clip)) list.Add(clip);
            }
            return groups;
        }

        private static void SetReference(UnityEngine.Object target, string property, UnityEngine.Object value)
        {
            var serialized = new SerializedObject(target);
            var field = serialized.FindProperty(property);
            if (field == null) throw new InvalidOperationException($"{target.GetType().Name} 找不到欄位 {property}");
            field.objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetBool(UnityEngine.Object target, string property, bool value)
        {
            var serialized = new SerializedObject(target);
            var field = serialized.FindProperty(property);
            if (field == null) throw new InvalidOperationException($"{target.GetType().Name} 找不到欄位 {property}");
            field.boolValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
