using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// Floating name above another player's avatar. Created at runtime on client peers only: never for the
/// local player's own avatar and never on the Server (its CCTV feeds stay unlabelled).
/// </summary>
public sealed class PlayerNameTag : MonoBehaviour
{
    const float VRHeadClearance = .3f;
    const float DesktopClearance = .25f;
    const float FallbackDesktopHeight = 1.2f;
    const float FontSize = 1.3f; // 3D TMP: font size 1 is about 0.1 m, so a line is ~13 cm tall.
    const float FullAlphaDistance = 8f;
    const float HiddenDistance = 15f;

    NetworkObject avatar;
    VRNetworkAvatar sheep;
    float desktopHeight;
    TextMeshPro label;
    string shownName;
    Color baseColor = Color.white;

    /// <summary>Adds a tag to a remote avatar on a client Runner; does nothing for the owner or the Server.</summary>
    public static void AttachTo(NetworkBehaviour owner)
    {
        var runner = owner.Runner;
        if (runner == null || !runner.IsClient || owner.Object.InputAuthority == runner.LocalPlayer) return;
        var go = new GameObject("PlayerNameTag");
        go.transform.SetParent(owner.transform, false);
        go.AddComponent<PlayerNameTag>().Initialize(owner);
    }

    void Initialize(NetworkBehaviour owner)
    {
        avatar = owner.Object;
        sheep = owner as VRNetworkAvatar;
        if (sheep == null)
        {
            // The penguin's height comes from its own visuals so a rescaled prefab still gets a clear label.
            desktopHeight = FallbackDesktopHeight;
            bool found = false;
            Bounds bounds = default;
            foreach (var visual in owner.GetComponentsInChildren<Renderer>())
            {
                if (!found) { bounds = visual.bounds; found = true; }
                else bounds.Encapsulate(visual.bounds);
            }
            if (found) desktopHeight = bounds.max.y - owner.transform.position.y + DesktopClearance;
        }

        label = gameObject.AddComponent<TextMeshPro>();
        var font = VRGameplayFont.Asset;
        if (font != null) label.font = font;
        label.richText = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.alignment = TextAlignmentOptions.Center;
        label.fontSize = FontSize;
        label.color = baseColor;
        label.rectTransform.sizeDelta = new Vector2(4f, 1f);
        // An outline keeps the name readable against bright sky and grass; the instance keeps the shared font clean.
        var material = label.fontMaterial;
        material.EnableKeyword(ShaderUtilities.Keyword_Outline);
        material.SetFloat(ShaderUtilities.ID_OutlineWidth, .25f);
        material.SetColor(ShaderUtilities.ID_OutlineColor, new Color(0f, 0f, 0f, .85f));
        label.text = string.Empty;
        label.enabled = false;
    }

    void LateUpdate()
    {
        if (avatar == null || !avatar.IsValid || label == null) return;
        var runner = avatar.Runner;
        var world = NetworkWorld.For(runner);
        string name = world != null ? world.DisplayNameFor(avatar.InputAuthority) : string.Empty;
        var viewer = ConnectionManager.For(runner)?.ViewCamera;
        if (string.IsNullOrEmpty(name) || viewer == null || !runner.GetVisible() || !TryGetAnchor(out var anchor))
        {
            label.enabled = false;
            return;
        }
        if (name != shownName) { shownName = name; label.text = name; }

        var eye = viewer.transform.position;
        float distance = Vector3.Distance(eye, anchor);
        float alpha = 1f - Mathf.InverseLerp(FullAlphaDistance, HiddenDistance, distance);
        label.enabled = alpha > 0f;
        if (!label.enabled) return;
        label.color = new Color(baseColor.r, baseColor.g, baseColor.b, alpha);

        // Face the viewer, but keep the text upright while they look up or down.
        var toViewer = eye - anchor;
        toViewer.y = 0f;
        var rotation = toViewer.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(-toViewer) : viewer.transform.rotation;
        transform.SetPositionAndRotation(anchor, rotation);
        // Cancel the avatar's own scale so every tag has the same physical size.
        var parentScale = transform.parent != null ? transform.parent.lossyScale : Vector3.one;
        transform.localScale = new Vector3(1f / Mathf.Max(1e-4f, Mathf.Abs(parentScale.x)),
            1f / Mathf.Max(1e-4f, Mathf.Abs(parentScale.y)), 1f / Mathf.Max(1e-4f, Mathf.Abs(parentScale.z)));
    }

    bool TryGetAnchor(out Vector3 anchor)
    {
        if (sheep != null)
        {
            anchor = default;
            if (!sheep.HasPose || !sheep.TryGetViewHeadPose(out anchor, out _)) return false;
            anchor += Vector3.up * VRHeadClearance;
            return true;
        }
        anchor = avatar.transform.position + Vector3.up * desktopHeight;
        return true;
    }
}
