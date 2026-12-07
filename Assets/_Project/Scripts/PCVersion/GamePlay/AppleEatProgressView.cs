using UnityEngine;

/// <summary>World-space eating bar above an apple. Hidden on the Server so the CCTV feed never shows it.</summary>
[DisallowMultipleComponent]
public sealed class AppleEatProgressView : MonoBehaviour
{
    [SerializeField] FruitPickup apple;
    [SerializeField, Tooltip("Root shown while progress is between 0 and 1; it faces the viewing camera.")]
    Transform barRoot;
    [SerializeField, Tooltip("Fill quad scaled along local X from the bar's left edge.")]
    Transform fill;
    [SerializeField, Min(0.01f), Tooltip("Full fill width in the bar root's local units.")]
    float fillWidth = 0.4f;

    void LateUpdate()
    {
        bool valid = apple != null && apple.Object != null && apple.Object.IsValid;
        float progress = valid ? apple.EatProgress : 0f;
        bool show = valid && !apple.Runner.IsServer && !apple.IsCollected && progress > 0.001f;
        if (barRoot.gameObject.activeSelf != show) barRoot.gameObject.SetActive(show);
        if (!show) return;
        fill.localScale = new Vector3(fillWidth * progress, fill.localScale.y, fill.localScale.z);
        fill.localPosition = new Vector3(-fillWidth * (1f - progress) * .5f, fill.localPosition.y, fill.localPosition.z);
        var view = Camera.main;
        if (view == null && Camera.allCamerasCount > 0) view = Camera.allCameras[0];
        if (view == null) return;
        Vector3 toCamera = view.transform.position - barRoot.position;
        toCamera.y = 0f;
        // Quads face -Z; point their back away from the camera so the front is visible.
        if (toCamera.sqrMagnitude > .0001f) barRoot.rotation = Quaternion.LookRotation(-toCamera.normalized, Vector3.up);
    }
}
