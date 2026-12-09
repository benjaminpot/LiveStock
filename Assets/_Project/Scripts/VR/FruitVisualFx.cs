using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Local-only apple/poop presentation: idle bobbing and the "turned into poop" show.
/// Every peer (VR clients and the CCTV server) runs it on its own clock; nothing is networked.
/// Only child visual transforms move, so FruitPickup's trigger and ray collider stay put.
///
/// Poop sequence: apple swells, shrinks away in a puff of smoke, then the poop
/// pops out (anticipate) -> launches up while growing and spinning -> hangs in the air
/// facing the local player's head on all three axes with a taunting wobble ->
/// falls back while shrinking to normal size -> lands with a few decaying bounces.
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

    [Header("Apple shrink + smoke")]
    [SerializeField, Min(0.01f), Tooltip("Seconds the eaten apple takes to swell and vanish before the poop appears.")]
    private float appleShrinkTime = 0.18f;
    [SerializeField, Min(1f), Tooltip("Scale the apple swells to before shrinking away.")]
    private float appleSwell = 1.25f;
    [SerializeField, Tooltip("Optional smoke prefab (e.g. a ParticleSystem). Leave empty to use generated grey puffs.")]
    private GameObject smokePrefab;
    [SerializeField, Range(0, 16)] private int puffCount = 9;
    [SerializeField] private Color puffColor = new Color(0.85f, 0.85f, 0.82f);
    [SerializeField, Min(0.05f)] private float puffLife = 0.6f;

    [Header("Poop pop")]
    [SerializeField, Min(0.01f), Tooltip("Pop out from nothing into a squashed crouch.")]
    private float anticipateTime = 0.12f;
    [SerializeField, Min(0.01f), Tooltip("Jump up, grow and spin.")]
    private float launchTime = 0.35f;
    [SerializeField, Min(0f), Tooltip("Hang in the air facing the player.")]
    private float presentTime = 0.8f;
    [SerializeField, Min(0.01f), Tooltip("Drop back and shrink to normal size.")]
    private float fallTime = 0.3f;
    [SerializeField, Min(0.01f), Tooltip("Total time of the landing bounces.")]
    private float bounceTime = 0.45f;
    [SerializeField, Min(0f), Tooltip("Peak height in metres above the rest position.")]
    private float launchHeight = 0.6f;
    [SerializeField, Min(1f), Tooltip("Scale multiplier while presenting in the air.")]
    private float peakScale = 1.8f;
    [SerializeField, Min(0), Tooltip("Extra full turns while launching before facing the player.")]
    private int popSpins = 2;
    [SerializeField, Range(0f, 0.5f)] private float squashAmount = 0.25f;
    [SerializeField, Range(0f, 45f), Tooltip("Head-shake angle while presenting.")]
    private float presentWobble = 15f;
    [SerializeField, Min(0f), Tooltip("Head-shakes per second while presenting.")]
    private float wobbleFrequency = 3f;
    [SerializeField, Range(0, 4)] private int bounceCount = 3;
    [SerializeField, Min(0f), Tooltip("Height in metres of the first landing bounce; later ones decay.")]
    private float firstBounceHeight = 0.12f;
    [SerializeField, Range(0f, 89f), Tooltip("Max up/down tilt while looking at the player's head.")]
    private float maxLookPitch = 60f;

    [Header("Poop look-at")]
    [SerializeField, Tooltip("Keep turning toward the local player after landing.")]
    private bool keepTracking = true;
    [SerializeField, Min(0f), Tooltip("Degrees per second while tracking after landing.")]
    private float trackTurnSpeed = 180f;
    [SerializeField, Tooltip("Added yaw if the poop model's front is not its +Z axis.")]
    private float yawOffset;

    private Vector3 appleBasePos, appleBaseScale, poopBasePos, poopBaseScale;
    private Quaternion appleBaseRot;
    private float phase, appleYaw;
    private bool armed, poopShown;
    private float popTime = -1f, poopYaw, startYaw;

    // Apple shrink state.
    private Renderer[] appleRenderers;
    private bool appleShrinking, smokeFired;
    private Vector3 smokeCenter;
    private float smokeSize = 0.1f;

    // Generated smoke puffs.
    private Transform[] puffs;
    private Vector3[] puffDirs;
    private float[] puffDist, puffSize, puffAge;
    private Material puffMaterial;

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
            appleBaseScale = appleVisual.localScale;
            appleRenderers = appleVisual.GetComponentsInChildren<Renderer>(true);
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

    void OnDisable()
    {
        if (appleShrinking) EndAppleShrink();
        if (puffs != null)
            for (int i = 0; i < puffs.Length; i++) { puffAge[i] = -1f; puffs[i].gameObject.SetActive(false); }
        if (popTime >= 0f && poopVisual != null)
        {
            popTime = -1f;
            ApplyRest(poopYaw);
        }
    }

    void OnDestroy()
    {
        if (puffMaterial != null) Destroy(puffMaterial);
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
        UpdatePuffs();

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
        ApplyRest(poopYaw);
    }

    void StartPop()
    {
        popTime = 0f;
        startYaw = transform.eulerAngles.y;
        poopYaw = startYaw;
        BeginAppleShrink();
    }

    // ---------------------------------------------------------------- poop sequence

    void AnimatePoop()
    {
        bool hasTarget = TryGetTargetYaw(out float targetYaw);
        if (!hasTarget) targetYaw = poopYaw;

        if (popTime < 0f)
        {
            if (keepTracking && hasTarget)
                poopYaw = Mathf.MoveTowardsAngle(poopYaw, targetYaw, trackTurnSpeed * Time.deltaTime);
            ApplyRest(poopYaw);
            return;
        }

        popTime += Time.deltaTime;
        UpdateAppleShrink(popTime);

        float sq = squashAmount;
        Quaternion faceYaw = Quaternion.Euler(0f, targetYaw, 0f);
        float tp = popTime - appleShrinkTime;

        // 0. Waiting for the apple to vanish.
        if (tp < 0f)
        {
            ApplyPoop(Quaternion.Euler(0f, startYaw, 0f), 0f, 0f, 0f);
            return;
        }

        // 1. Anticipate: pop out of nothing into a squashed crouch.
        if (tp < anticipateTime)
        {
            float n = tp / anticipateTime;
            ApplyPoop(Quaternion.Euler(0f, startYaw, 0f), 0f, EaseOutBack(n), -sq * n);
            return;
        }
        tp -= anticipateTime;

        // 2. Launch: jump up, grow with overshoot, spin round to face the player.
        if (tp < launchTime)
        {
            float n = tp / launchTime;
            float e = 1f - Mathf.Pow(1f - n, 3f);
            float yaw = Mathf.LerpUnclamped(startYaw, targetYaw + 360f * popSpins + DeltaToTarget(startYaw, targetYaw), e);
            float size = Mathf.LerpUnclamped(1f, peakScale, EaseOutBack(n));
            float stretch = sq * (1.2f * Mathf.Sin(n * Mathf.PI) - (1f - n));
            ApplyPoop(Quaternion.Euler(0f, yaw, 0f), launchHeight * e, size, stretch);
            return;
        }
        tp -= launchTime;

        // 3. Present: hover big in the air, look straight at the player's head (3 axes) and shake.
        if (tp < presentTime)
        {
            float n = tp / presentTime;
            float blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(n / 0.2f));
            float env = blend * (1f - Mathf.SmoothStep(0.8f, 1f, n));
            float wave = Mathf.Sin(tp * Mathf.PI * 2f * wobbleFrequency);
            Quaternion rot = Quaternion.Slerp(faceYaw, LookAtHead(faceYaw), blend)
                             * Quaternion.Euler(0f, wave * presentWobble * env, wave * presentWobble * 0.5f * env);
            float size = peakScale * (1f + 0.06f * Mathf.Sin(tp * Mathf.PI * 4f * wobbleFrequency) * env);
            float height = launchHeight + Mathf.Sin(n * Mathf.PI) * 0.04f;
            ApplyPoop(rot, height, size, 0f);
            return;
        }
        tp -= presentTime;

        // 4. Fall: drop back to the rest position, shrink to normal size, turn upright.
        if (tp < fallTime)
        {
            float n = tp / fallTime;
            float s = Mathf.SmoothStep(0f, 1f, n);
            Quaternion rot = Quaternion.Slerp(LookAtHead(faceYaw), faceYaw, s);
            ApplyPoop(rot, launchHeight * (1f - n * n), Mathf.Lerp(peakScale, 1f, s), sq * 0.6f * n);
            return;
        }
        tp -= fallTime;

        // 5. Land: a few decaying bounces with squash on each contact.
        if (bounceCount > 0 && tp < bounceTime)
        {
            float total = 0f;
            for (int i = 0; i < bounceCount; i++) total += Mathf.Sqrt(Mathf.Pow(0.45f, i));
            float u = tp / bounceTime * total;
            for (int i = 0; i < bounceCount; i++)
            {
                float len = Mathf.Sqrt(Mathf.Pow(0.45f, i));
                if (u > len && i < bounceCount - 1) { u -= len; continue; }
                float a = Mathf.Clamp01(u / len);
                float h = firstBounceHeight * Mathf.Pow(0.45f, i);
                float decay = Mathf.Pow(0.6f, i);
                float stretch = sq * decay * (0.6f * Mathf.Sin(a * Mathf.PI) - Mathf.Max(0f, 1f - a * 4f));
                ApplyPoop(faceYaw, 4f * a * (1f - a) * h, 1f, stretch);
                break;
            }
            return;
        }

        // Done: settle at rest, facing the player.
        popTime = -1f;
        poopYaw = targetYaw;
        ApplyRest(poopYaw);
    }

    static float DeltaToTarget(float from, float to) => from - to + Mathf.DeltaAngle(from, to);

    static float EaseOutBack(float x)
    {
        const float c1 = 1.70158f, c3 = c1 + 1f;
        float k = x - 1f;
        return 1f + c3 * k * k * k + c1 * k * k;
    }

    void ApplyRest(float yaw) => ApplyPoop(Quaternion.Euler(0f, yaw, 0f), 0f, 1f, 0f);

    /// <param name="rotation">World rotation before yawOffset.</param>
    /// <param name="height">Metres above the rest position.</param>
    /// <param name="size">Uniform scale multiplier.</param>
    /// <param name="stretch">Positive stretches tall and thin, negative squashes flat and wide.</param>
    void ApplyPoop(Quaternion rotation, float height, float size, float stretch)
    {
        poopVisual.localPosition = poopBasePos + transform.InverseTransformVector(Vector3.up * height);
        poopVisual.rotation = rotation * Quaternion.Euler(0f, yawOffset, 0f);
        float w = size * (1f - stretch * 0.5f), h = size * (1f + stretch);
        poopVisual.localScale = Vector3.Scale(poopBaseScale, new Vector3(w, h, w));
    }

    /// <summary>Full 3-axis rotation pointing the poop at the local player's head (pitch clamped).</summary>
    Quaternion LookAtHead(Quaternion fallback)
    {
        if (!TryGetHead(out Vector3 head)) return fallback;
        Vector3 to = head - poopVisual.position;
        if (to.sqrMagnitude < 0.0001f) return fallback;
        Vector3 e = Quaternion.LookRotation(to).eulerAngles;
        float pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, e.x), -maxLookPitch, maxLookPitch);
        return Quaternion.Euler(pitch, e.y, 0f);
    }

    /// <summary>Yaw that points the poop at this peer's own player head (per-Runner in Multi-Peer).</summary>
    bool TryGetTargetYaw(out float yaw)
    {
        yaw = 0f;
        if (!TryGetHead(out Vector3 head)) return false;
        Vector3 to = head - poopVisual.position;
        to.y = 0f;
        if (to.sqrMagnitude < 0.0001f) return false;
        yaw = Quaternion.LookRotation(to).eulerAngles.y;
        return true;
    }

    bool TryGetHead(out Vector3 head)
    {
        var avatar = pickup != null ? VRNetworkAvatar.LocalFor(pickup.Runner) : null;
        if (avatar != null && avatar.TryGetViewHeadPose(out head, out _)) return true;
        if (Camera.main != null) { head = Camera.main.transform.position; return true; }
        head = default;
        return false;
    }

    // ---------------------------------------------------------------- apple shrink

    void BeginAppleShrink()
    {
        smokeFired = false;
        if (appleVisual == null || appleRenderers == null || appleRenderers.Length == 0)
        {
            smokeCenter = poopVisual.position;
            FireSmoke();
            return;
        }
        Bounds b = appleRenderers[0].bounds;
        for (int i = 1; i < appleRenderers.Length; i++) b.Encapsulate(appleRenderers[i].bounds);
        smokeCenter = b.center;
        float s = Mathf.Max(b.size.x, b.size.y, b.size.z);
        smokeSize = s > 0.001f ? s : 0.1f;
        appleShrinking = true;
    }

    void UpdateAppleShrink(float t)
    {
        if (!appleShrinking) return;
        float n = t / appleShrinkTime;
        if (!smokeFired && n >= 0.5f) FireSmoke();
        if (n >= 1f) { EndAppleShrink(); return; }
        // FruitPickup hid the apple via forceRenderingOff; show it again just for the shrink.
        foreach (var r in appleRenderers) if (r != null) r.forceRenderingOff = false;
        float s = n < 0.35f
            ? Mathf.Lerp(1f, appleSwell, n / 0.35f)
            : appleSwell * (1f - Mathf.Pow((n - 0.35f) / 0.65f, 2f));
        appleVisual.localScale = appleBaseScale * s;
    }

    void EndAppleShrink()
    {
        appleShrinking = false;
        if (!smokeFired) FireSmoke();
        appleVisual.localScale = appleBaseScale;
        // Hand the apple back to FruitPickup's collected state (hidden on clients that see poop).
        foreach (var r in appleRenderers) if (r != null) r.forceRenderingOff = true;
    }

    // ---------------------------------------------------------------- smoke

    void FireSmoke()
    {
        smokeFired = true;
        if (smokePrefab != null)
        {
            var fx = Instantiate(smokePrefab, smokeCenter, Quaternion.identity);
            Destroy(fx, 3f);
            return;
        }
        if (puffCount <= 0) return;
        EnsurePuffs();
        for (int i = 0; i < puffs.Length; i++)
        {
            Vector3 d = Random.onUnitSphere;
            d.y = Mathf.Abs(d.y) * 0.6f + 0.2f;
            puffDirs[i] = d.normalized;
            puffDist[i] = smokeSize * Random.Range(1.1f, 1.8f);
            puffSize[i] = smokeSize * Random.Range(0.35f, 0.6f);
            puffAge[i] = 0f;
            puffs[i].position = smokeCenter;
            puffs[i].localScale = Vector3.zero;
            puffs[i].gameObject.SetActive(true);
        }
    }

    void EnsurePuffs()
    {
        if (puffs != null && puffs.Length == puffCount) return;
        if (puffMaterial == null)
        {
            Renderer src = poopVisual != null ? poopVisual.GetComponentInChildren<Renderer>(true) : null;
            if (src == null && appleRenderers != null && appleRenderers.Length > 0) src = appleRenderers[0];
            puffMaterial = src != null && src.sharedMaterial != null
                ? new Material(src.sharedMaterial)
                : new Material(Shader.Find("Universal Render Pipeline/Lit"));
            puffMaterial.name = "SmokePuff (runtime)";
            if (puffMaterial.HasProperty("_BaseMap")) puffMaterial.SetTexture("_BaseMap", null);
            if (puffMaterial.HasProperty("_MainTex")) puffMaterial.SetTexture("_MainTex", null);
            if (puffMaterial.HasProperty("_BaseColor")) puffMaterial.SetColor("_BaseColor", puffColor);
            if (puffMaterial.HasProperty("_Color")) puffMaterial.SetColor("_Color", puffColor);
            if (puffMaterial.HasProperty("_Smoothness")) puffMaterial.SetFloat("_Smoothness", 0f);
            puffMaterial.DisableKeyword("_EMISSION");
        }
        puffs = new Transform[puffCount];
        puffDirs = new Vector3[puffCount];
        puffDist = new float[puffCount];
        puffSize = new float[puffCount];
        puffAge = new float[puffCount];
        for (int i = 0; i < puffCount; i++)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            DestroyImmediate(go.GetComponent<Collider>());
            go.name = "SmokePuff";
            go.layer = gameObject.layer;
            go.transform.SetParent(transform, false);
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = puffMaterial;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.SetActive(false);
            puffs[i] = go.transform;
            puffAge[i] = -1f;
        }
    }

    void UpdatePuffs()
    {
        if (puffs == null) return;
        for (int i = 0; i < puffs.Length; i++)
        {
            if (puffAge[i] < 0f) continue;
            puffAge[i] += Time.deltaTime;
            float u = puffAge[i] / puffLife;
            if (u >= 1f)
            {
                puffAge[i] = -1f;
                puffs[i].gameObject.SetActive(false);
                continue;
            }
            float travel = 1f - Mathf.Pow(1f - u, 3f);
            puffs[i].position = smokeCenter + puffDirs[i] * (puffDist[i] * travel) + Vector3.up * (smokeSize * 0.5f * u);
            float s = u < 0.25f ? EaseOutBack(u / 0.25f) : 1f - Mathf.Pow((u - 0.25f) / 0.75f, 2f);
            puffs[i].localScale = Vector3.one * (puffSize[i] * s) / Mathf.Max(0.0001f, transform.lossyScale.x);
        }
    }
}
