using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LiveStock.Skins
{
    /// <summary>
    /// Menu_VRClient 的選羊介面：「&lt; [外觀名稱] &gt;」，放在玩家名稱欄右側（名稱欄會縮短讓出空間）。
    /// 由 ConnectionManager 在執行期建立，按鈕複製選單上既有的按鈕，所以 VR 射線點擊照常運作。
    /// 選擇存在 <see cref="SheepSkinChoice"/>；本機羊身體會即時換色，玩家可以在鏡子裡看到。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SheepSkinPicker : MonoBehaviour
    {
        const float NameWidthRatio = 0.58f;
        const float Gap = 10f;

        SheepSkinCatalog catalog;
        Image swatch;
        TMP_Text label;

        /// <summary>在名稱輸入框右側建立選擇器；沒有外觀資料或只有一種可選外觀時不建立。</summary>
        public static SheepSkinPicker CreateBeside(TMP_InputField nameInput, Button buttonTemplate)
        {
            var catalog = SheepSkinCatalog.Load();
            if (nameInput == null || buttonTemplate == null || catalog == null) return null;
            int selectable = 0;
            for (int i = 0; i < catalog.Count; i++) if (catalog.IsPlayerSelectable(i)) selectable++;
            if (selectable < 2) return null;
            var existing = nameInput.transform.parent.GetComponentInChildren<SheepSkinPicker>(true);
            if (existing != null) return existing;

            var nameRect = (RectTransform)nameInput.transform;
            float width = nameRect.rect.width, height = nameRect.rect.height;
            // 以名稱欄的左緣為基準，名稱欄縮短，右側讓給選擇器。
            float nameWidth = width * NameWidthRatio;
            nameRect.anchoredPosition += new Vector2((nameWidth - width) * nameRect.pivot.x, 0f);
            nameRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, nameWidth);

            var go = new GameObject("SheepSkinPicker", typeof(RectTransform));
            go.layer = nameInput.gameObject.layer;
            var rect = (RectTransform)go.transform;
            rect.SetParent(nameRect.parent, false);
            rect.SetSiblingIndex(nameRect.GetSiblingIndex() + 1);
            rect.anchorMin = nameRect.anchorMin;
            rect.anchorMax = nameRect.anchorMax;
            rect.pivot = new Vector2(0f, nameRect.pivot.y);
            float pickerWidth = width - nameWidth - Gap;
            // 原本名稱欄左緣的位置 + 新名稱欄寬 + 間距。
            Vector2 originLeft = nameRect.anchoredPosition + new Vector2(-nameRect.pivot.x * nameWidth, 0f);
            rect.anchoredPosition = originLeft + new Vector2(nameWidth + Gap, 0f);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, pickerWidth);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);

            var picker = go.AddComponent<SheepSkinPicker>();
            picker.Build(catalog, rect, buttonTemplate, nameInput);
            return picker;
        }

        void Build(SheepSkinCatalog source, RectTransform root, Button template, TMP_InputField nameInput)
        {
            catalog = source;
            float width = root.rect.width, height = root.rect.height;
            float arrow = Mathf.Min(height * 0.7f, width * 0.25f);

            CreateArrow(root, template, "<", 0f, arrow, -1);
            CreateArrow(root, template, ">", width - arrow, arrow, +1);

            var swatchGo = new GameObject("Swatch", typeof(RectTransform), typeof(Image));
            swatchGo.layer = root.gameObject.layer;
            var swatchRect = (RectTransform)swatchGo.transform;
            swatchRect.SetParent(root, false);
            Place(swatchRect, arrow + Gap * 0.5f, width - 2f * arrow - Gap, height * 0.7f);
            swatch = swatchGo.GetComponent<Image>();
            swatch.raycastTarget = false;
            var background = nameInput.GetComponent<Image>();
            if (background != null && background.sprite != null)
            {
                swatch.sprite = background.sprite;
                swatch.type = background.type;
            }

            var labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.layer = root.gameObject.layer;
            var labelRect = (RectTransform)labelGo.transform;
            labelRect.SetParent(swatchRect, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            label = labelGo.AddComponent<TextMeshProUGUI>();
            var font = VRGameplayFont.Asset;
            if (font != null) label.font = font;
            else if (nameInput.textComponent != null) label.font = nameInput.textComponent.font;
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 12;
            label.fontSizeMax = nameInput.textComponent != null ? nameInput.textComponent.fontSize : 36;
            label.raycastTarget = false;

            Refresh(SheepSkinChoice.Current);
        }

        void OnEnable() => SheepSkinChoice.Changed += Refresh;
        void OnDisable() => SheepSkinChoice.Changed -= Refresh;

        void CreateArrow(RectTransform root, Button template, string text, float x, float size, int step)
        {
            var go = Instantiate(template.gameObject, root, false);
            go.name = step < 0 ? "PreviousSkin" : "NextSkin";
            go.SetActive(true);
            var button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent(); // 不帶走 Connect 按鈕的事件。
            button.interactable = true;
            button.onClick.AddListener(() => Step(step));
            Place((RectTransform)go.transform, x, size, size);
            foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
            {
                t.text = text;
                t.enableAutoSizing = true;
                t.fontSizeMin = 10;
            }
        }

        static void Place(RectTransform rect, float x, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(x, 0f);
            rect.sizeDelta = new Vector2(width, height);
            rect.localScale = Vector3.one;
            rect.localRotation = Quaternion.identity;
        }

        void Step(int step) => SheepSkinChoice.Set(catalog.NextPlayerSelectable(SheepSkinChoice.Current, step));

        void Refresh(int index)
        {
            var skin = catalog != null ? catalog.Get(index) : null;
            if (skin == null || label == null) return;
            label.text = skin.DisplayName;
            swatch.color = skin.SwatchColor;
            float luminance = 0.2126f * skin.SwatchColor.r + 0.7152f * skin.SwatchColor.g + 0.0722f * skin.SwatchColor.b;
            label.color = luminance > 0.55f ? new Color(0.12f, 0.12f, 0.12f) : Color.white;
        }
    }
}
