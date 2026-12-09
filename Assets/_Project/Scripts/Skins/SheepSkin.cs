using System;
using UnityEngine;

namespace LiveStock.Skins
{
    /// <summary>
    /// 一種羊的外觀（白羊、黑羊、山羊…）。素材包的顏色差在「網格部件」而不是材質，
    /// 所以這裡記錄每個部件的 Mesh 與它綁定的骨頭名稱；<see cref="SheepSkinApplier"/> 依名稱接到羊身上的骨架。
    /// 由 Tools/LiveStock/Sheep Skins/Generate Skins 從素材包 prefab 自動產生，不建議手動編輯 Parts。
    /// </summary>
    [CreateAssetMenu(menuName = "LiveStock/Sheep Skin", fileName = "SheepSkin")]
    public sealed class SheepSkin : ScriptableObject
    {
        [Serializable]
        public struct Part
        {
            public Mesh Mesh;
            [Tooltip("依 Mesh bindposes 順序排列的骨頭名稱（*_joint）。")]
            public string[] Bones;
            public string RootBone;
            public Bounds LocalBounds;
            [Tooltip("前腳可伸長的兩骨頭蒙皮；需要 Bone2 與畫面外更新。")]
            public bool Stretch;
        }

        [Tooltip("穩定的識別字，server_config.yml 的 npc.skinWeights 用它指定權重。")]
        public string Id = "white";
        [Tooltip("選單顯示的名稱。")]
        public string DisplayName = "白羊";
        [Tooltip("選單按鈕或標籤的代表色。")]
        public Color SwatchColor = Color.white;
        [Min(0), Tooltip("NPC 隨機生成的權重；0 = NPC 不會用這個外觀。")]
        public float NpcWeight = 1f;
        [Tooltip("玩家能否在 Menu_VRClient 選這個外觀。建議只開放 NPC 也會出現的外觀，否則玩家無法混進羊群。")]
        public bool PlayerSelectable = true;
        public Part[] Parts = Array.Empty<Part>();
    }
}
