using UnityEngine;

/// <summary>
/// Local-only apple/poop presentation: idle bobbing and the "turned into poop" jump.
/// Every peer (VR clients and the CCTV server) runs it on its own clock; nothing is networked.
/// Only child visual transforms move, so FruitPickup's trigger and ray collider stay put.
/// </summary>
[DisallowMultipleComponent]
public class FruitVisualFx : MonoBehaviour
{
    [SerializeField] private FruitPickup pickup;
    [SerializeField, Tooltip("Child holding only the apple mesh (no colliders).")]
    private Transform appleVisual;
    [SerializeField, Tooltip("FruitPickup's poop visual root; FruitPickup toggles it, this script moves it.")]
    private Transform poopVisual;

    [Header("Apple idle")]
    [SerializeField, Min(0f)] private float bobHeight = 0.04f;
    [SerializeField, Min(0.1f)] private float bobPeriod = 2f;
    [SerializeField, Tooltip("Degrees per second around world up.")]
    private float spinSpeed = 30f;

    [Header("Poop pop")]
    [SerializeField, Min(0.1f)] private float popDuration = 0.75f;
    [SerializeField, Min(0f)] private float popHeight = 0.35f;
    [SerializeField, Min(0f), Tooltip("Extra full turns while airborne before facing the player.")]
    private int popSpins = 2;
    [SerializeField, Range(0f, 0.5f)] private float squash = 0.2f;

    [Header("Poop look-at")]
    [SerializeField, Tooltip("Keep turning toward the local player after landing.")]
    private bool keepTracking = true;
    [SerializeField, Min(0f), Tooltip("Degrees per second while tracking after landing.")]
    private float trackTurnSpeed = 180f;
    [SerializeField, Tooltip("Added yaw if the poop model's front is not its +Z axis.")]
    private float yawOffset;

    private Vector3 appleBasePos, poopBasePos, poopBaseScale;
    private Quaternion appleBaseRot;
    private float phase, appleYaw;
    private bool armed, poopShown;
    private float popTime = -1f, poopYaw;

    void Reset()
    {
        pickup = GetComponent<FruitPickup>();
    }

    void Awake()
    {
        if (pickup == null) pickup = GetComponent<FruitPickup>();
        if (appleVisual != null)
        {
            appleBasePos = appleVisual.localPosition;
            appleBaseRot = appleVisual.localRotation;
        }
        if (poopVisual != null)
        {
            poopBasePos = poopVisual.localPosition;
            poopBaseScale = poopVisual.localScale;
        }
        // Desynchronise neighbouring apples so the field does not bob in unison.
        Vector3 p = transform.position;
        phase = Mathf.Repeat(p.x * 12.9898f + p.z * 78.233f, 1f) * Mathf.PI * 2f;
        appleYaw = phase * Mathf.Rad2Deg;
    }

    void LateUpdate()
    {
        float t = Time.time;
        if (appleVisual != null && appleVisual.gameObject.activeInHierarchy)
        {
            float y = Mathf.Sin(t * Mathf.PI * 2f / bobPeriod + phase) * bobHeight;
            appleYaw += spinSpeed * Time.deltaTime;
            appleVisual.localPosition = appleBasePos + Vector3.up * y;
            appleVisual.localRotation = Quaternion.AngleAxis(appleYaw, Vector3.up) * appleBaseRot;
        }

        if (poopVisual == null) return;
        bool shown = poopVisual.gameObject.activeInHierarchy;
        // Arm only after Spawned has applied the replicated state, so late joiners see a settled poop.
        if (!armed)
        {
            if (pickup == null || pickup.Object == null || !pickup.Object.IsValid) return;
            armed = true;
            poopShown = shown;
            if (shown) SnapPoop();
            return;
        }
        if (shown && !poopShown) StartPop();
        poopShown = shown;
        if (shown) AnimatePoop();
    }

    void SnapPoop()
    {
        popTime = -1f;
        poopYaw = TryGetTargetYaw(out float yaw) ? yaw : transform.eulerAngles.y;
        ApplyPoop(0f, 0f, 1f, 1f);
    }

    void StartPop()
    {
        popTime = 0f;
        poopYaw = transform.eulerAngles.y;
    }

    void AnimatePoop()
    {
        bool hasTarget = TryGetTargetYaw(out float targetYaw);
        if (!hasTarget) targetYaw = poopYaw;

        if (popTime >= 0f)
        {
            popTime += Time.deltaTime;
            float n = Mathf.Clamp01(popTime / popDuration);
            float ease = 1f - Mathf.Pow(1f - n, 3f);
            // Spin from the start yaw through extra turns and land facing the player.
            float yaw = Mathf.LerpUnclamped(poopYaw, targetYaw + 360f * popSpins + DeltaToTarget(poopYaw, targetYaw), ease);
            float height = 4f * n * (1f - n) * popHeight;
            // Stretch on the way up, squash on landing.
            float stretch = n < 0.85f ? Mathf.Sin(n / 0.85f * Mathf.PI) * squash : -Mathf.Sin((n - 0.85f) / 0.15f * Mathf.PI) * squash;
            ApplyPoop(yaw, height, 1f - stretch * 0.5f, 1f + stretch);
            if (n >= 1f)
            {
                popTime = -1f;
                poopYaw = targetYaw;
                ApplyPoop(poopYaw, 0f, 1f, 1f);
            }
            return;
        }

        if (keepTracking && hasTarget)
            poopYaw = Mathf.MoveTowardsAngle(poopYaw, targetYaw, trackTurnSpeed * Time.deltaTime);
        ApplyPoop(poopYaw, 0f, 1f, 1f);
    }

    static float DeltaToTarget(float from, float to) => from - to + Mathf.DeltaAngle(from, to);

    void ApplyPoop(float yaw, float height, float widthScale, float heightScale)
    {
        poopVisual.localPosition = poopBasePos + transform.InverseTransformVector(Vector3.up * height);
        poopVisual.rotation = Quaternion.Euler(0f, yaw + yawOffset, 0f);
        poopVisual.localScale = Vector3.Scale(poopBaseScale, new Vector3(widthScale, heightScale, widthScale));
    }

    /// <summary>Yaw that points the poop at this peer's own player head (per-Runner in Multi-Peer).</summary>
    bool TryGetTargetYaw(out float yaw)
    {
        yaw = 0f;
        Vector3 head;
        var avatar = pickup != null ? VRNetworkAvatar.LocalFor(pickup.Runner) : null;
        if (avatar != null && avatar.TryGetViewHeadPose(out head, out _)) { }
        else if (Camera.main != null) head = Camera.main.transform.position;
        else return false;
        Vector3 to = head - poopVisual.position;
        to.y = 0f;
        if (to.sqrMagnitude < 0.0001f) return false;
        yaw = Quaternion.LookRotation(to).eulerAngles.y;
        return true;
    }
}
