using Fusion;
using Oculus.Interaction;
using UnityEngine;

/// <summary>A server-eaten apple: players stand in range and lower their head; fake apples turn into poop.</summary>
public class FruitPickup : NetworkBehaviour
{
    [SerializeField, Tooltip("The original large sphere trigger; eating still requires body overlap.")]
    private SphereCollider proximityTrigger;
    [SerializeField, Tooltip("The small solid collider on the apple, not the proximity trigger.")]
    private Collider rayCollider;
    [SerializeField] private RayInteractable rayInteractable;

    [Header("Eating")]
    [SerializeField, Min(0.1f), Tooltip("Seconds of continuous head-down eating needed to finish this apple.")]
    private float eatSeconds = 3f;
    [SerializeField, Min(0.1f), Tooltip("Seconds for a full progress bar to drain back to zero after eating stops.")]
    private float drainSeconds = 3f;
    [SerializeField, Range(0f, 89f), Tooltip("Minimum downward head pitch (degrees below horizontal) that counts as eating.")]
    private float headDownAngle = 30f;

    [Header("Fake apple")]
    [SerializeField, Tooltip("Shown to VR clients after a fake apple is eaten. The Server (CCTV) keeps showing the apple.")]
    private GameObject poopVisual;
    [SerializeField, Tooltip("Optional child that renders eating progress; excluded from the apple's own visuals.")]
    private GameObject progressVisual;

    [Networked, OnChangedRender(nameof(ApplyCollected))] public NetworkBool IsCollected { get; private set; }
    /// <summary>Set only when a fake apple is eaten, so Clients cannot tell fakes apart beforehand.</summary>
    [Networked, OnChangedRender(nameof(ApplyCollected))] public NetworkBool IsPoop { get; private set; }
    /// <summary>Normalised eating progress, 0..1, replicated for the progress bar.</summary>
    [Networked] public float EatProgress { get; private set; }

    private Renderer[] visuals;
    private Collider[] colliders;
    private bool appliedCollected, appliedPoop;
    // Server-only: never networked, so Clients and the CCTV page cannot inspect it.
    private bool isFake;
    public Collider RayCollider => rayCollider;
    public float EatSeconds => eatSeconds;
    /// <summary>True only on the State Authority for an apple assigned as fake.</summary>
    public bool IsFakeOnServer => Object != null && Object.IsValid && Object.HasStateAuthority && isFake;

    void Awake()
    {
        var all = GetComponentsInChildren<Renderer>(true);
        var own = new System.Collections.Generic.List<Renderer>(all.Length);
        foreach (var visual in all)
            if (!IsUnder(visual.transform, poopVisual) && !IsUnder(visual.transform, progressVisual)) own.Add(visual);
        visuals = own.ToArray();
        colliders = GetComponentsInChildren<Collider>(true);
        if (poopVisual != null) poopVisual.SetActive(false);
    }

    static bool IsUnder(Transform child, GameObject root) => root != null && child.IsChildOf(root.transform);

    public override void Spawned() => ApplyCollected();

    public override void FixedUpdateNetwork()
    {
        // Physics must reflect collection even on a Client whose rendering is hidden in Multi-Peer.
        if (appliedCollected != IsCollected || appliedPoop != IsPoop) ApplyCollected();
    }

    /// <summary>Tests the same capsule-versus-trigger rule for local feedback and the server.</summary>
    public bool IsNearby(PlayerBodyPose body) => body.Overlaps(proximityTrigger);

    /// <summary>True when the head looks down at least the configured angle below horizontal.</summary>
    public bool IsHeadDown(Vector3 headForward)
    {
        if (headForward.sqrMagnitude < .0001f) return false;
        float pitchDown = Mathf.Asin(Mathf.Clamp(-headForward.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
        return pitchDown >= headDownAngle;
    }

    /// <summary>Server-only: marks this apple as fake before players can reach it.</summary>
    public void SetFakeAsServer(bool fake)
    {
        if (Object != null && Object.IsValid && Object.HasStateAuthority && !IsCollected) isFake = fake;
    }

    /// <summary>Server-only: advances or drains progress. Returns true on the tick eating completes.</summary>
    public bool TickEatingAsServer(bool beingEaten, float deltaTime)
    {
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority || IsCollected) return false;
        float next = beingEaten ? EatProgress + deltaTime / eatSeconds : EatProgress - deltaTime / drainSeconds;
        next = Mathf.Clamp01(next);
        if (!Mathf.Approximately(next, EatProgress)) EatProgress = next;
        return beingEaten && next >= 1f && CollectAsServer();
    }

    /// <summary>Called after NetworkWorld validates the eating player. Fake apples become poop.</summary>
    public bool CollectAsServer()
    {
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority || IsCollected) return false;
        IsPoop = isFake;
        IsCollected = true;
        EatProgress = 0f;
        ApplyCollected();
        return true;
    }

    /// <summary>Keeps collected meshes hidden even when Fusion reapplies the selected peer's renderer visibility.</summary>
    void ApplyCollected()
    {
        appliedCollected = IsCollected;
        appliedPoop = IsPoop;
        // The Server renders the CCTV feed, so hunters keep seeing an apple where a fake one was eaten.
        bool serverView = Runner != null && Runner.IsServer;
        bool showPoop = IsCollected && IsPoop && !serverView;
        bool hideApple = IsCollected && !(IsPoop && serverView);
        foreach (var visual in visuals) visual.forceRenderingOff = hideApple;
        foreach (var collider in colliders) collider.enabled = !IsCollected;
        if (rayInteractable != null) rayInteractable.enabled = !IsCollected;
        if (poopVisual != null) poopVisual.SetActive(showPoop);
    }

    /// <summary>Retains the offline test entry; network apples are eaten through the server.</summary>
    public void Collect()
    {
        if (Object != null && Object.IsValid) return;
        if (FruitManager.Instance == null) return;
        FruitManager.Instance.CollectFruitCount();
        gameObject.SetActive(false);
    }

    void OnTriggerEnter(Collider other)
    {
        if (Object != null && Object.IsValid) return;
        if (other.CompareTag("Player")) other.GetComponentInParent<PlayerControl>()?.EnterFruitRange(this);
    }

    void OnTriggerExit(Collider other)
    {
        if (Object != null && Object.IsValid) return;
        if (other.CompareTag("Player")) other.GetComponentInParent<PlayerControl>()?.ExitFruitRange(this);
    }
}
