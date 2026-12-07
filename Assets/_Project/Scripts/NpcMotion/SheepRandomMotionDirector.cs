using UnityEngine;

namespace LiveStock.NpcMotion
{
    /// <summary>
    /// 暫時的分組控制器：依權重隨機換組，停留時間取自該組的 durationRange。
    ///
    /// 之後要依 AnimalNPC 狀態播動畫時，另寫一個控制器呼叫 player.PlayGroup("eat") 等，
    /// 再停用或移除這個元件即可，播放器與動畫庫都不用改。
    /// 網路模式下只在 State Authority 啟用（由 NetworkNpcAuthorityGate 控制）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SheepRandomMotionDirector : MonoBehaviour
    {
        [SerializeField] private SheepNpcMotionPlayer player;
        [SerializeField, Tooltip("換組時避免連續抽到同一組（只剩一組可選時除外）。")]
        private bool avoidSameGroup = true;
        [SerializeField, Tooltip("一開始先播這一組；留空則隨機。")]
        private string startGroup = "";

        private float nextChangeTime;

        private void Reset() => player = GetComponent<SheepNpcMotionPlayer>();

        private void OnEnable()
        {
            if (player == null) player = GetComponent<SheepNpcMotionPlayer>();
            nextChangeTime = 0f;
        }

        private void Update()
        {
            if (player == null || !player.AutoPick || !player.IsReady || Time.time < nextChangeTime) return;

            SheepMotionLibrary library = player.Library;
            int group = -1;
            if (player.CurrentGroupIndex < 0 && !string.IsNullOrWhiteSpace(startGroup))
                group = library.IndexOf(startGroup);
            if (group < 0)
                group = library.PickRandomGroup(avoidSameGroup ? player.CurrentGroupIndex : -1);
            if (group < 0)
            {
                nextChangeTime = Time.time + 1f;
                return;
            }

            player.PlayGroup(group, true);
            Vector2 range = library.GetGroup(group).durationRange;
            float min = Mathf.Max(0.5f, Mathf.Min(range.x, range.y));
            float max = Mathf.Max(min, Mathf.Max(range.x, range.y));
            nextChangeTime = Time.time + Random.Range(min, max);
        }
    }
}
