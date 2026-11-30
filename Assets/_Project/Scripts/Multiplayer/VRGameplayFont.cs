using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

/// <summary>Runtime CJK font for VR status text, including messages added after the original static atlas.</summary>
public static class VRGameplayFont
{
    private static TMP_FontAsset asset;

    public static TMP_FontAsset Asset
    {
        get
        {
            if (asset != null) return asset;
            var source = Resources.Load<Font>("GameplayStatusCJK");
            if (source == null)
            {
                Debug.LogError("[VRGameplayFont] Missing Resources/GameplayStatusCJK font.");
                return null;
            }
            asset = TMP_FontAsset.CreateFontAsset(source, 56, 5, GlyphRenderMode.SDFAA, 2048, 2048);
            if (asset == null) Debug.LogError("[VRGameplayFont] Could not create the CJK TMP font asset.");
            return asset;
        }
    }
}
