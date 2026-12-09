using System.Collections.Generic;
using UnityEngine;

namespace LiveStock.Skins
{
    /// <summary>
    /// 把 <see cref="SheepSkin"/> 套到這隻羊：重用羊身上既有的 SkinnedMeshRenderer（部件槽），
    /// 換掉 Mesh 與骨頭，用不到的槽把 Mesh 設成 null（不改 enabled，避免和其他腳本的顯示開關打架）。
    /// 不連網；NPC 與玩家由 SheepSkinSync 呼叫，本機第一人稱身體開啟 <see cref="followLocalChoice"/>。
    /// 執行順序很早，讓預留槽在其他元件快取 Renderer 之前就存在。
    /// </summary>
    [DefaultExecutionOrder(-2000)]
    [DisallowMultipleComponent]
    [AddComponentMenu("LiveStock/Sheep Skin Applier")]
    public sealed class SheepSkinApplier : MonoBehaviour
    {
        [SerializeField, Tooltip("羊身體的部件槽；Setup 工具會自動填入並預留山羊需要的額外槽。留空時執行期自動尋找。")]
        List<SkinnedMeshRenderer> slots = new();
        [SerializeField, Tooltip("本機玩家的羊身體：跟著 Menu_VRClient 的選擇即時換外觀。網路羊請保持關閉。")]
        bool followLocalChoice;

        readonly Dictionary<string, Transform> bones = new();
        int appliedIndex = -1;
        // 原 prefab 每個部件槽的 Layer（依綁定的根骨頭記錄）。本機 VR 身體把頭、下巴、脖子、角放在 VR_NO_SEEN，
        // 換外觀時部件會換到別的槽，所以 Layer 要跟著部件走，不能留在槽上。
        readonly Dictionary<string, int> originalLayerByRoot = new();
        int headLayer = -1, bodyLayer;
        bool layersCaptured;

        /// <summary>目前套用的外觀 index；-1 表示仍是 prefab 原本的模型。</summary>
        public int AppliedIndex => appliedIndex;
        public IReadOnlyList<SkinnedMeshRenderer> Slots => slots;

        void Awake()
        {
            EnsureSlots();
            CaptureOriginalLayers();
            if (followLocalChoice)
            {
                SheepSkinChoice.Changed += OnLocalChoiceChanged;
                Apply(SheepSkinChoice.Current);
            }
        }

        void OnDestroy()
        {
            if (followLocalChoice) SheepSkinChoice.Changed -= OnLocalChoiceChanged;
        }

        void OnLocalChoiceChanged(int index) => Apply(index);

        /// <summary>套用外觀；index 不合法時改用預設外觀。沒有 catalog 時不做任何事。</summary>
        public bool Apply(int index)
        {
            var catalog = SheepSkinCatalog.Load();
            if (catalog == null || catalog.Count == 0) return false;
            index = catalog.Sanitize(index);
            if (index == appliedIndex) return true;
            var skin = catalog.Get(index);
            if (skin == null || skin.Parts == null || skin.Parts.Length == 0) return false;

            EnsureSlots();
            if (slots.Count == 0) return false;
            CaptureOriginalLayers();
            if (bones.Count == 0) CollectBones();
            EnsureSpareSlots(skin.Parts.Length);

            int used = 0;
            foreach (var part in skin.Parts)
            {
                if (used >= slots.Count) break;
                if (!TryResolve(part, out var partBones, out var root))
                {
                    Debug.LogWarning($"[SheepSkinApplier] {name}: 外觀 {skin.Id} 的部件 {part.Mesh?.name} 找不到骨頭，略過。", this);
                    continue;
                }
                var slot = slots[used++];
                slot.sharedMesh = part.Mesh;
                slot.bones = partBones;
                slot.rootBone = root;
                slot.localBounds = part.LocalBounds;
                slot.quality = part.Stretch ? SkinQuality.Bone2 : SkinQuality.Auto;
                slot.updateWhenOffscreen = part.Stretch;
                slot.gameObject.layer = LayerFor(root);
            }
            for (int i = used; i < slots.Count; i++)
                if (slots[i] != null) slots[i].sharedMesh = null;
            appliedIndex = index;
            return true;
        }

        /// <summary>在套用任何外觀前記下原本的 Layer 配置（頭部 Layer 與身體 Layer）。</summary>
        void CaptureOriginalLayers()
        {
            if (layersCaptured || appliedIndex != -1 || slots.Count == 0) return;
            layersCaptured = true;
            bodyLayer = slots[0] != null ? slots[0].gameObject.layer : 0;
            bool bodyFound = false;
            foreach (var slot in slots)
            {
                if (slot == null || slot.sharedMesh == null || slot.rootBone == null) continue;
                int layer = slot.gameObject.layer;
                originalLayerByRoot[slot.rootBone.name] = layer;
                if (IsHeadBone(slot.rootBone)) headLayer = layer;
                else if (!bodyFound && layer == 0) { bodyLayer = layer; bodyFound = true; }
            }
        }

        /// <summary>頭部（脖子以下的骨頭：頭、下巴、耳朵/角）用原本頭部的 Layer，其他部件用原本同根骨頭或身體的 Layer。</summary>
        int LayerFor(Transform root)
        {
            if (root == null) return bodyLayer;
            if (headLayer >= 0 && IsHeadBone(root)) return headLayer;
            return originalLayerByRoot.TryGetValue(root.name, out int layer) && layer != headLayer ? layer : bodyLayer;
        }

        static bool IsHeadBone(Transform bone)
        {
            for (var t = bone; t != null; t = t.parent)
            {
                if (t.name == "Neck_M_joint") return true;
                if (!t.name.EndsWith("_joint")) return false;
            }
            return false;
        }

        bool TryResolve(SheepSkin.Part part, out Transform[] partBones, out Transform root)
        {
            partBones = null;
            root = null;
            if (part.Mesh == null || part.Bones == null || part.Bones.Length == 0) return false;
            partBones = new Transform[part.Bones.Length];
            for (int i = 0; i < part.Bones.Length; i++)
                if (!bones.TryGetValue(part.Bones[i], out partBones[i])) return false;
            if (string.IsNullOrEmpty(part.RootBone) || !bones.TryGetValue(part.RootBone, out root)) root = partBones[0];
            return true;
        }

        /// <summary>羊身體的部件：骨頭全部是 *_joint 的 SkinnedMeshRenderer（排除手部模型等其他蒙皮）。</summary>
        public static bool IsBodyRenderer(SkinnedMeshRenderer renderer)
        {
            if (renderer == null) return false;
            var rendererBones = renderer.bones;
            if (rendererBones == null || rendererBones.Length == 0) return false;
            foreach (var bone in rendererBones)
                if (bone == null || !bone.name.EndsWith("_joint")) return false;
            return true;
        }

        /// <summary>Editor 與執行期共用：找出部件槽（不建立新槽）。</summary>
        public void EnsureSlots()
        {
            slots.RemoveAll(slot => slot == null);
            if (slots.Count > 0) return;
            foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (IsBodyRenderer(renderer)) slots.Add(renderer);
        }

        /// <summary>預留到 <paramref name="count"/> 個槽；新槽複製第一個槽的顯示設定。Setup 工具會在 prefab 裡先建好。</summary>
        public void EnsureSpareSlots(int count)
        {
            EnsureSlots();
            if (slots.Count == 0) return;
            var template = slots[0];
            for (int n = slots.Count; n < count; n++)
            {
                var go = new GameObject($"SkinSlot{n + 1}");
                go.layer = template.gameObject.layer;
                go.transform.SetParent(template.transform.parent, false);
                var slot = go.AddComponent<SkinnedMeshRenderer>();
                slot.sharedMaterials = template.sharedMaterials;
                slot.shadowCastingMode = template.shadowCastingMode;
                slot.receiveShadows = template.receiveShadows;
                slot.renderingLayerMask = template.renderingLayerMask;
                slot.lightProbeUsage = template.lightProbeUsage;
                slot.forceRenderingOff = template.forceRenderingOff;
                slot.enabled = template.enabled;
                slots.Add(slot);
            }
        }

        void CollectBones()
        {
            bones.Clear();
            // 從部件綁定的骨頭往上找到骨架最上層的 *_joint，只收這副骨架，避免抓到場景裡其他羊。
            Transform top = null;
            foreach (var slot in slots)
            {
                if (slot == null) continue;
                var start = slot.rootBone != null ? slot.rootBone : slot.bones.Length > 0 ? slot.bones[0] : null;
                if (start == null) continue;
                top = start;
                while (top.parent != null && top.parent.name.EndsWith("_joint") && top.parent.IsChildOf(transform)) top = top.parent;
                break;
            }
            if (top == null) top = transform;
            foreach (var bone in top.GetComponentsInChildren<Transform>(true))
                if (bone.name.EndsWith("_joint") && !bones.ContainsKey(bone.name)) bones.Add(bone.name, bone);
        }
    }
}
