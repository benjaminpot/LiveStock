using System;
using UnityEngine;

namespace LiveStock.Skins
{
    /// <summary>
    /// 這台裝置上玩家選的羊外觀（存在 PlayerPrefs）。Menu_VRClient 的選擇器改它，
    /// 本機第一人稱的羊身體與連線 token 讀它。
    /// </summary>
    public static class SheepSkinChoice
    {
        const string PrefsKey = "LiveStock.SheepSkin";

        /// <summary>外觀改變時通知（例如本機羊身體立刻換色，鏡子裡就看得到）。</summary>
        public static event Action<int> Changed;

        static int? current;

        /// <summary>目前選擇；沒存過或不合法時用 catalog 的預設外觀。</summary>
        public static int Current
        {
            get
            {
                if (current.HasValue) return current.Value;
                var catalog = SheepSkinCatalog.Load();
                int saved = PlayerPrefs.GetInt(PrefsKey, -1);
                current = catalog == null ? Mathf.Max(0, saved)
                    : catalog.IsPlayerSelectable(saved) ? saved : catalog.SafeDefault;
                return current.Value;
            }
        }

        public static void Set(int index)
        {
            var catalog = SheepSkinCatalog.Load();
            if (catalog != null && !catalog.IsPlayerSelectable(index)) return;
            if (current.HasValue && current.Value == index) return;
            current = index;
            PlayerPrefs.SetInt(PrefsKey, index);
            PlayerPrefs.Save();
            Changed?.Invoke(index);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { current = null; Changed = null; }
    }
}
