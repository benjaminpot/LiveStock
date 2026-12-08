using System;
using System.Globalization;
using UnityEngine;

namespace LiveStock.Skins
{
    /// <summary>
    /// 所有羊外觀的清單；陣列 index 就是網路上同步的外觀 ID，也是玩家存在 PlayerPrefs 的值，
    /// 所以新增外觀請加在最後面，不要重新排序。放在 Resources/SheepSkinCatalog，執行時用 <see cref="Load"/> 取得。
    /// </summary>
    [CreateAssetMenu(menuName = "LiveStock/Sheep Skin Catalog", fileName = ResourcePath)]
    public sealed class SheepSkinCatalog : ScriptableObject
    {
        public const string ResourcePath = "SheepSkinCatalog";

        public SheepSkin[] Skins = Array.Empty<SheepSkin>();
        [Min(0), Tooltip("找不到或不合法的外觀時改用這個 index（通常是白羊）。")]
        public int DefaultIndex;

        static SheepSkinCatalog cached;
        static bool loadAttempted;

        /// <summary>Resources 裡的外觀清單；專案還沒產生時回傳 null，所有功能維持原本的白羊。</summary>
        public static SheepSkinCatalog Load()
        {
            if (cached != null || loadAttempted) return cached;
            loadAttempted = true;
            cached = Resources.Load<SheepSkinCatalog>(ResourcePath);
            if (cached == null)
                Debug.LogWarning("[SheepSkinCatalog] Resources/SheepSkinCatalog 不存在；請執行 Tools/LiveStock/Sheep Skins/Setup All。");
            return cached;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetCache() { cached = null; loadAttempted = false; }

        public int Count => Skins != null ? Skins.Length : 0;

        public bool IsValid(int index) => index >= 0 && index < Count && Skins[index] != null;

        public int SafeDefault => IsValid(DefaultIndex) ? DefaultIndex : FirstValid();

        public SheepSkin Get(int index) => IsValid(index) ? Skins[index] : null;

        public int Sanitize(int index) => IsValid(index) ? index : SafeDefault;

        public bool IsPlayerSelectable(int index) => IsValid(index) && Skins[index].PlayerSelectable;

        /// <summary>任何外觀最多有幾個部件（山羊比綿羊多），羊身上要預留這麼多 renderer。</summary>
        public int MaxParts
        {
            get
            {
                int max = 0;
                for (int i = 0; i < Count; i++)
                    if (Skins[i] != null && Skins[i].Parts != null) max = Mathf.Max(max, Skins[i].Parts.Length);
                return max;
            }
        }

        public int IndexOf(string id)
        {
            for (int i = 0; i < Count; i++)
                if (Skins[i] != null && string.Equals(Skins[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>從 <paramref name="from"/> 往 <paramref name="step"/> 方向找下一個玩家可選的外觀。</summary>
        public int NextPlayerSelectable(int from, int step)
        {
            if (Count == 0) return 0;
            step = step >= 0 ? 1 : -1;
            int index = from;
            for (int i = 0; i < Count; i++)
            {
                index = ((index + step) % Count + Count) % Count;
                if (IsPlayerSelectable(index)) return index;
            }
            return Sanitize(from);
        }

        /// <summary>
        /// NPC 權重。<paramref name="overrides"/> 是 server_config.yml 的 npc.skinWeights，格式
        /// 「white:60, cream:25, dark:15」；有寫到的外觀用設定值，沒寫到的為 0。空字串時用各外觀的 NpcWeight。
        /// </summary>
        public float[] ResolveNpcWeights(string overrides, UnityEngine.Object logContext = null)
        {
            var weights = new float[Count];
            if (string.IsNullOrWhiteSpace(overrides))
            {
                for (int i = 0; i < Count; i++) weights[i] = Skins[i] != null ? Mathf.Max(0f, Skins[i].NpcWeight) : 0f;
                return weights;
            }
            foreach (var entry in overrides.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = entry.Split(':');
                int index = pair.Length == 2 ? IndexOf(pair[0].Trim()) : -1;
                if (index < 0 || !float.TryParse(pair[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float weight))
                {
                    Debug.LogWarning($"[SheepSkinCatalog] npc.skinWeights 無法解析「{entry.Trim()}」，格式為 id:權重。", logContext);
                    continue;
                }
                weights[index] = Mathf.Max(0f, weight);
            }
            return weights;
        }

        /// <summary>依權重抽一個外觀；全部為 0 時用預設外觀。</summary>
        public int PickWeighted(System.Random random, float[] weights)
        {
            float total = 0f;
            for (int i = 0; i < weights.Length; i++) if (IsValid(i)) total += weights[i];
            if (total <= 0f) return SafeDefault;
            double roll = random.NextDouble() * total;
            for (int i = 0; i < weights.Length; i++)
            {
                if (!IsValid(i) || weights[i] <= 0f) continue;
                roll -= weights[i];
                if (roll < 0) return i;
            }
            return SafeDefault;
        }

        int FirstValid()
        {
            for (int i = 0; i < Count; i++) if (Skins[i] != null) return i;
            return 0;
        }
    }
}
