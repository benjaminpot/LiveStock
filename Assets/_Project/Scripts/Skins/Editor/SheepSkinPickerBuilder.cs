using System;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace LiveStock.Skins.Editor
{
    /// <summary>
    /// 在目前開啟場景的 LogInMenu 上建立「換造型」小木牌按鈕：放在 Player name 標題列右側、右緣對齊名稱輸入框，
    /// 沿用選單的木牌圖、Connect 按鈕的按壓色與深棕字色。重複執行會先移除舊的再重建。
    /// </summary>
    public static class SheepSkinPickerBuilder
    {
        const string ObjectName = "SheepSkinButton";
        const string PlankSprite = "Assets/_Project/Art/option broad.png";
        const string CjkFont = "Assets/TextMesh Pro/Resources/Fonts & Materials/NotoSansTC-VariableFont_wght SDF.asset";

        // LogInMenu 是 640x648 的世界空間 Canvas（中心錨點）。這些數值對齊實際畫出來的木框，而不是 RectTransform。
        static readonly Vector2 Position = new(138f, 274f);   // Player name 標題的視覺中線；右緣 ≈ 名稱框木框右緣 x=226
        static readonly Vector2 PlankVisual = new(176f, 54f);  // 木牌實際可見大小，維持素材原本約 3.2:1 的比例
        // option broad 圖的木牌只佔圖寬 95%、圖高 39%，其餘是透明邊。
        const float PlankWidthRatio = 0.95f, PlankHeightRatio = 0.393f;
        static readonly Color Brown = new(0.333f, 0.149f, 0.094f, 1f);
        static readonly Color Cream = new(0.976f, 0.878f, 0.749f, 1f); // 名稱輸入框內的底色

        [MenuItem("Tools/LiveStock/Sheep Skins/Add Skin Button To LogInMenu", priority = 20)]
        public static void BuildInActiveScene() => Build(true);

        public static GameObject Build(bool save)
        {
            var menu = UnityEngine.Object.FindObjectsByType<RectTransform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .FirstOrDefault(t => t.name == "LogInMenu" && t.GetComponent<Canvas>() != null);
            if (menu == null) throw new InvalidOperationException("目前場景沒有 LogInMenu（請開 Menu_VRClient）。");
            var connect = menu.GetComponentsInChildren<Button>(true).FirstOrDefault(b => b.name == "ConnectButton");
            var plank = AssetDatabase.LoadAllAssetsAtPath(PlankSprite).OfType<Sprite>().FirstOrDefault();
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(CjkFont);
            var knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
            if (plank == null || font == null) throw new InvalidOperationException("找不到木牌圖或 NotoSansTC 字型。");

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Add sheep skin button");
            var old = menu.Find(ObjectName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            // 木牌：Image 不接收射線（透明邊很大，會擋到下面的名稱輸入框），點擊交給 HitArea。
            var root = Create(ObjectName, menu, Position, new Vector2(PlankVisual.x / PlankWidthRatio, PlankVisual.y / PlankHeightRatio));
            var image = Undo.AddComponent<Image>(root.gameObject);
            image.sprite = plank;
            image.preserveAspect = false;
            image.raycastTarget = false;
            var button = Undo.AddComponent<Button>(root.gameObject);
            button.targetGraphic = image;
            if (connect != null) { button.colors = connect.colors; button.transition = connect.transition; }
            var nav = button.navigation; nav.mode = Navigation.Mode.None; button.navigation = nav;

            var hit = Create("HitArea", root, Vector2.zero, PlankVisual);
            var hitImage = Undo.AddComponent<Image>(hit.gameObject);
            hitImage.color = Color.clear; // 只當點擊範圍，不畫任何東西。

            // 色點：深棕外圈 + 奶油色內圈（名稱框底色），白羊與黑羊在木頭上都看得清楚。
            var ring = Create("SwatchRing", root, new Vector2(-58f, 0f), new Vector2(34f, 34f));
            var ringImage = Undo.AddComponent<Image>(ring.gameObject);
            ringImage.sprite = knob; ringImage.color = Brown; ringImage.raycastTarget = false;
            var inner = Create("SwatchInner", ring, Vector2.zero, new Vector2(29f, 29f));
            var innerImage = Undo.AddComponent<Image>(inner.gameObject);
            innerImage.sprite = knob; innerImage.color = Cream; innerImage.raycastTarget = false;
            var swatch = Create("Swatch", ring, Vector2.zero, new Vector2(22f, 22f));
            var swatchImage = Undo.AddComponent<Image>(swatch.gameObject);
            swatchImage.sprite = knob; swatchImage.color = Color.white; swatchImage.raycastTarget = false;

            var label = Text(Create("Label", root, new Vector2(4f, 1f), new Vector2(86f, 44f)), font, "白羊", 27f, TextAlignmentOptions.MidlineLeft);
            var arrow = Text(Create("Arrow", root, new Vector2(67f, 3f), new Vector2(24f, 48f)), font, "›", 44f, TextAlignmentOptions.Center);

            var picker = Undo.AddComponent<SheepSkinPicker>(root.gameObject);
            var so = new SerializedObject(picker);
            so.FindProperty("nextButton").objectReferenceValue = button;
            so.FindProperty("swatch").objectReferenceValue = swatchImage;
            so.FindProperty("label").objectReferenceValue = label;
            so.ApplyModifiedPropertiesWithoutUndo();

            // 預覽目前造型，讓場景裡看到的就是實際的樣子。
            var catalog = SheepSkinCatalog.Load();
            var skin = catalog != null ? catalog.Get(catalog.SafeDefault) : null;
            if (skin != null) { label.text = skin.DisplayName; swatchImage.color = skin.SwatchColor; }

            EditorSceneManager.MarkSceneDirty(menu.gameObject.scene);
            if (save) EditorSceneManager.SaveScene(menu.gameObject.scene);
            return root.gameObject;
        }

        static RectTransform Create(string name, Transform parent, Vector2 position, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Create " + name);
            go.layer = parent.gameObject.layer;
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return rect;
        }

        static TextMeshProUGUI Text(RectTransform rect, TMP_FontAsset font, string text, float size, TextAlignmentOptions alignment)
        {
            var tmp = Undo.AddComponent<TextMeshProUGUI>(rect.gameObject);
            tmp.font = font;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.color = Brown;
            tmp.alignment = alignment;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            // NotoSansTC 在小字時筆畫偏細：粗體加同色描邊，在頭盔裡才讀得清楚。
            tmp.fontStyle = FontStyles.Bold;
            tmp.outlineColor = Brown;
            tmp.outlineWidth = 0.12f;
            return tmp;
        }
    }
}
