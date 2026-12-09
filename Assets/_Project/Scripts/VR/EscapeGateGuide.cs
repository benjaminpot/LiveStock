using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// Map-scene guide: after the Server opens the escape gates, shows each local player a world-space arrow
/// in front of their view that points to the nearest <see cref="EscapeGateMarker"/>. Never shown on the Server (CCTV).
/// </summary>
[DisallowMultipleComponent]
public sealed class EscapeGateGuide : MonoBehaviour
{
    [SerializeField, Tooltip("Arrow prefab; its local +Z is the pointing direction.")]
    GameObject arrowPrefab;
    [SerializeField, Min(0.1f), Tooltip("Horizontal distance in front of the head.")]
    float forwardDistance = 0.9f;
    [SerializeField, Tooltip("Vertical offset from the head, negative is below eye level.")]
    float heightOffset = -0.35f;
    [SerializeField, Min(0f), Tooltip("Hide the arrow when closer than this to the nearest gate, in metres.")]
    float arriveDistance = 2f;
    [SerializeField, Min(0f), Tooltip("Follow smoothing; 0 snaps every frame.")]
    float followSharpness = 12f;

    NetworkRunner runner;
    GameObject arrow;
    TMP_Text distanceText;

    void LateUpdate()
    {
        bool show = TryGetView(out var head, out var world) && world.EscapeGatesOpen;
        EscapeGateMarker target = null;
        float distance = 0f;
        if (show)
        {
            target = EscapeGateMarker.Nearest(gameObject.scene, head.position, out distance);
            show = target != null && distance > arriveDistance;
        }
        if (show && arrow == null) CreateArrow();
        if (arrow == null) return;
        bool appeared = show && !arrow.activeSelf;
        if (arrow.activeSelf != show) arrow.SetActive(show);
        if (!show) return;

        Vector3 flatForward = head.forward;
        flatForward.y = 0f;
        if (flatForward.sqrMagnitude < .0001f) flatForward = head.up;
        flatForward.y = 0f;
        flatForward.Normalize();
        Vector3 goalPosition = head.position + flatForward * forwardDistance + Vector3.up * heightOffset;
        Vector3 toGate = target.transform.position - goalPosition;
        toGate.y = 0f;
        var goalRotation = toGate.sqrMagnitude > .0001f ? Quaternion.LookRotation(toGate.normalized, Vector3.up) : arrow.transform.rotation;
        float t = appeared || followSharpness <= 0f ? 1f : 1f - Mathf.Exp(-followSharpness * Time.deltaTime);
        arrow.transform.SetPositionAndRotation(Vector3.Lerp(arrow.transform.position, goalPosition, t),
            Quaternion.Slerp(arrow.transform.rotation, goalRotation, t));
        if (distanceText != null)
        {
            distanceText.text = $"{distance:0} m";
            // Keep the label readable from the player's side regardless of the arrow's heading.
            distanceText.transform.rotation = Quaternion.LookRotation(distanceText.transform.position - head.position, Vector3.up);
        }
    }

    /// <summary>Finds this scene copy's local client and its eye transform. False on the Server or when not playing.</summary>
    bool TryGetView(out Transform head, out NetworkWorld world)
    {
        head = null;
        world = null;
        if (runner == null || !runner.IsRunning) runner = FindRunner();
        if (runner == null || runner.IsServer) return false;
        var client = ConnectionManager.For(runner);
        var gameplay = client != null ? client.GetComponent<PlayerGameplay>() : null;
        if (gameplay == null || !gameplay.CanInteract || !client.ViewSelected) return false;
        world = NetworkWorld.For(runner);
        if (world == null || world.Object == null || !world.Object.IsValid) return false;
        if (client.IsDesktop)
        {
            var desktop = client.GetComponentInChildren<DesktopTestPlayer>(true);
            head = desktop != null && desktop.ViewCamera != null ? desktop.ViewCamera.transform : null;
        }
        else if (client.IsVRPreview && client.PreviewCamera != null) head = client.PreviewCamera.transform;
        else head = client.GetComponent<VRClientPoseSource>()?.HeadAnchor;
        return head != null;
    }

    NetworkRunner FindRunner()
    {
        foreach (var candidate in NetworkRunner.Instances)
        {
            if (candidate == null || !candidate.IsRunning) continue;
            var marker = FlowSceneMarker.For(candidate);
            if (marker != null && marker.gameObject.scene == gameObject.scene) return candidate;
        }
        return null;
    }

    void CreateArrow()
    {
        if (arrowPrefab == null) return;
        arrow = Instantiate(arrowPrefab, transform);
        arrow.name = arrowPrefab.name;
        distanceText = arrow.GetComponentInChildren<TMP_Text>(true);
        if (distanceText != null && VRGameplayFont.Asset != null) distanceText.font = VRGameplayFont.Asset;
        // Multi-Peer Editor tests hide each runner's world separately; register the runtime arrow with this runner.
        if (runner.Config.PeerMode == NetworkProjectConfig.PeerModes.Multiple && !Application.isBatchMode)
            runner.AddVisibilityNodes(arrow);
        arrow.SetActive(false);
    }

    void OnDisable()
    {
        if (arrow != null) arrow.SetActive(false);
    }
}
