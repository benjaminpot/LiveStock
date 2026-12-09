using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LiveStock.Skins
{
    /// <summary>
    /// Menu_VRClient LogInMenu 上的「換造型」小木牌按鈕：顯示目前造型的色點與名稱，按一下換下一個可選造型。
    /// 按鈕做在場景裡（Tools/LiveStock/Sheep Skins/Add Skin Button To LogInMenu），這個元件只負責綁定與更新。
    /// 選擇存在 <see cref="SheepSkinChoice"/>；本機羊身體會即時換色，玩家可以在鏡子裡看到。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("LiveStock/Sheep Skin Picker")]
    public sealed class SheepSkinPicker : MonoBehaviour
    {
        [SerializeField] Button nextButton;
        [SerializeField, Tooltip("顯示目前造型代表色的圓點。")] Image swatch;
        [SerializeField, Tooltip("目前造型的名稱。")] TMP_Text label;

        SheepSkinCatalog catalog;

        void Awake()
        {
            catalog = SheepSkinCatalog.Load();
            // 桌機玩家不是羊；只有一種可選造型（或還沒產生造型資料）時，按鈕也沒有意義。
            var connection = FindAnyObjectByType<ConnectionManager>(FindObjectsInactive.Include);
            if ((connection != null && connection.IsDesktop) || catalog == null
                || catalog.NextPlayerSelectable(SheepSkinChoice.Current, 1) == SheepSkinChoice.Current)
            {
                gameObject.SetActive(false);
                return;
            }
            if (nextButton != null) nextButton.onClick.AddListener(Next);
        }

        void OnEnable()
        {
            SheepSkinChoice.Changed += Refresh;
            Refresh(SheepSkinChoice.Current);
        }

        void OnDisable() => SheepSkinChoice.Changed -= Refresh;

        public void Next()
        {
            if (catalog != null) SheepSkinChoice.Set(catalog.NextPlayerSelectable(SheepSkinChoice.Current, 1));
        }

        void Refresh(int index)
        {
            var skin = catalog != null ? catalog.Get(index) : null;
            if (skin == null) return;
            if (label != null) label.text = skin.DisplayName;
            if (swatch != null) swatch.color = skin.SwatchColor;
        }
    }
}
