using System;
using System.Collections.Generic;
using UnityEngine;

namespace LiveStock.NpcMotion
{
    /// <summary>頭部與雙手是分開錄製的，可任意組合，因此分成兩個頻道。</summary>
    public enum SheepMotionChannel
    {
        Head = 0,
        Hands = 1
    }

    /// <summary>
    /// NPC 羊的動畫庫：自訂多個分組（例如 eat / walk / run），
    /// 每組各有一份頭部清單與雙手清單，播放時會各自隨機抽一個來搭配。
    /// 所有 NPC 共用同一份資產，改一次全部生效。
    /// </summary>
    [CreateAssetMenu(fileName = "SheepMotionLibrary", menuName = "LiveStock/Sheep NPC Motion Library", order = 211)]
    public sealed class SheepMotionLibrary : ScriptableObject
    {
        /// <summary>網路以 byte 傳動畫編號，255 保留給「回到預設姿勢」。</summary>
        public const int MaxClipsPerChannel = 254;

        [Serializable]
        public sealed class Group
        {
            [Tooltip("分組名稱，之後由狀態控制器用名稱呼叫，例如 eat、walk、run。")]
            public string name = "walk";
            [Min(0f), Tooltip("隨機換組時被抽中的權重，0 表示不會被隨機抽到（仍可用名稱指定）。")]
            public float weight = 1f;
            [Tooltip("隨機換組時，這組要停留幾秒（最小值, 最大值）。")]
            public Vector2 durationRange = new Vector2(8f, 15f);
            [Tooltip("頭部動畫清單。留空時頭部回到預設姿勢。")]
            public List<AnimationClip> headClips = new List<AnimationClip>();
            [Tooltip("雙手動畫清單。留空時雙手回到預設姿勢。")]
            public List<AnimationClip> handClips = new List<AnimationClip>();

            public List<AnimationClip> Clips(SheepMotionChannel channel) =>
                channel == SheepMotionChannel.Head ? headClips : handClips;
        }

        public List<Group> groups = new List<Group>();

        public int GroupCount => groups != null ? groups.Count : 0;

        public Group GetGroup(int index) =>
            groups != null && index >= 0 && index < groups.Count ? groups[index] : null;

        /// <summary>依名稱找分組（不分大小寫），找不到回傳 -1。</summary>
        public int IndexOf(string groupName)
        {
            if (groups == null || string.IsNullOrWhiteSpace(groupName)) return -1;
            for (int i = 0; i < groups.Count; i++)
                if (groups[i] != null && string.Equals(groups[i].name?.Trim(), groupName.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        /// <summary>依權重隨機抽一組。exclude 為不想連續抽到的分組，只剩它可選時仍會回傳它。</summary>
        public int PickRandomGroup(int exclude = -1)
        {
            if (groups == null || groups.Count == 0) return -1;

            float total = 0f;
            for (int i = 0; i < groups.Count; i++)
                if (i != exclude && groups[i] != null) total += Mathf.Max(0f, groups[i].weight);

            if (total <= 0f)
                return exclude >= 0 && exclude < groups.Count && groups[exclude] != null ? exclude : -1;

            float roll = UnityEngine.Random.value * total;
            int last = -1;
            for (int i = 0; i < groups.Count; i++)
            {
                if (i == exclude || groups[i] == null || groups[i].weight <= 0f) continue;
                last = i;
                roll -= groups[i].weight;
                if (roll <= 0f) return i;
            }
            return last;
        }

        /// <summary>收集某頻道在所有分組中用到的動畫（去重、保持順序）。</summary>
        public List<AnimationClip> CollectClips(SheepMotionChannel channel)
        {
            var result = new List<AnimationClip>();
            var seen = new HashSet<AnimationClip>();
            if (groups == null) return result;
            foreach (Group group in groups)
            {
                if (group == null) continue;
                foreach (AnimationClip clip in group.Clips(channel))
                    if (clip != null && !clip.legacy && clip.length > 0f && seen.Add(clip))
                        result.Add(clip);
            }
            return result;
        }
    }
}
