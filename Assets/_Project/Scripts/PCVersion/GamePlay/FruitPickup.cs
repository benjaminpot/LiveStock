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

    [Header("Eating sound")]
    [SerializeField, Tooltip("Local 3D source used to play the bite sound on each peer.")]
    private AudioSource eatingAudioSource;
    [SerializeField, Tooltip("Played once when a real apple is collected.")]
    private AudioClip appleSuccessSound;
    [SerializeField, Tooltip("Played once where the fake apple is revealed as poop.")]
    private AudioClip appleFailureSound;
    [SerializeField, Min(0f), Tooltip("Distance at which the apple bite sound starts to fade.")]
    private float biteMinDistance = 1f;
    [SerializeField, Min(0.1f), Tooltip("Distance at which the apple bite sound becomes inaudible.")]
    private float biteMaxDistance = 12f;

    [Networked, OnChangedRender(nameof(ApplyCollected))] public NetworkBool IsCollected { get; private set; }
    /// <summary>Set only when a fake apple is eaten, so Clients cannot tell fakes apart beforehand.</summary>
    [Networked, OnChangedRender(nameof(ApplyCollected))] public NetworkBool IsPoop { get; private set; }
    /// <summary>Normalised eating progress, 0..1, replicated for the progress bar.</summary>
    [Networked] public float EatProgress { get; private set; }

    private Renderer[] visuals;
    private Collider[] colliders;
    private bool appliedCollected, appliedPoop;
    private float previousEatProgress;
    private float lastProgressIncreaseTime = float.NegativeInfinity;
    private float nextBiteTime;
    private bool hasObservedEatProgress;
    // Server-only: never networked, so Clients and the CCTV page cannot inspect it.
    private bool isFake;
    public Collider RayCollider => rayCollider;
    /// <summary>The (inactive) poop model shown for eaten fake apples; audience poop rain clones it.</summary>
    public GameObject PoopVisualTemplate => poopVisual;
    public float EatSeconds => eatSeconds;
    /// <summary>True only on the State Authority for an apple assigned as fake.</summary>
    public bool IsFakeOnServer => Object != null && Object.IsValid && Object.HasStateAuthority && isFake;

    void Awake()
    {
        if (eatingAudioSource == null) eatingAudioSource = GetComponent<AudioSource>();
        if (eatingAudioSource != null)
        {
            eatingAudioSource.spatialBlend = 1f;
            eatingAudioSource.rolloffMode = AudioRolloffMode.Linear;
            eatingAudioSource.minDistance = biteMinDistance;
            eatingAudioSource.maxDistance = Mathf.Max(biteMaxDistance, biteMinDistance + 0.1f);
        }
        var all = GetComponentsInChildren<Renderer>(true);
        var own = new System.Collections.Generic.List<Renderer>(all.Length);
        foreach (var visual in all)
            if (!IsUnder(visual.transform, poopVisual) && !IsUnder(visual.transform, progressVisual)) own.Add(visual);
        visuals = own.ToArray();
        colliders = GetComponentsInChildren<Collider>(true);
        if (poopVisual != null) poopVisual.SetActive(false);
    }

    static bool IsUnder(Transform child, GameObject root) => root != null && child.IsChildOf(root.transform);

    public override void Spawned()
    {
        ApplyCollectedState(playTransitionSound: false);
        previousEatProgress = EatProgress;
        hasObservedEatProgress = true;
    }

    public override void Render()
    {
        if (Object == null || !Object.IsValid || !hasObservedEatProgress) return;

        float progress = EatProgress;
        if (progress > previousEatProgress + 0.00001f)
            lastProgressIncreaseTime = Time.time;
        else if (progress < previousEatProgress - 0.00001f)
            lastProgressIncreaseTime = float.NegativeInfinity;
        previousEatProgress = progress;

        if (IsCollected || eatingAudioSource == null || eatingAudioSource.clip == null) return;

        // EatProgress already replicates. Each peer infers active eating locally, avoiding a
        // separate network event while keeping the 3D source anchored to this apple.
        float updateGrace = Mathf.Max(Runner.DeltaTime * 2f, 0.1f);
        bool isBeingEaten = Time.time - lastProgressIncreaseTime <= updateGrace;
        if (!isBeingEaten || Time.time < nextBiteTime) return;

        eatingAudioSource.PlayOneShot(eatingAudioSource.clip);
        nextBiteTime = Time.time + eatingAudioSource.clip.length;
    }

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
    void ApplyCollected() => ApplyCollectedState(playTransitionSound: true);

    void ApplyCollectedState(bool playTransitionSound)
    {
        bool justCollected = !appliedCollected && IsCollected;
        appliedCollected = IsCollected;
        appliedPoop = IsPoop;
        // The Server renders the CCTV feed: every eaten apple (real or fake) simply vanishes there.
        // VR clients still see a fake apple turn into poop.
        bool serverView = Runner != null && Runner.IsServer;
        bool showPoop = IsCollected && IsPoop && !serverView;
        bool hideApple = IsCollected;
        foreach (var visual in visuals)
        {
            if (visual == null) continue;
            visual.forceRenderingOff = hideApple;
            // forceRenderingOff alone can be undone by other visibility code (e.g. FruitVisualFx, view
            // selection); on the CCTV Server deactivate the mesh objects too so the feed never keeps them.
            if (serverView && visual.gameObject != gameObject && visual.gameObject.activeSelf == hideApple)
                visual.gameObject.SetActive(!hideApple);
        }
        foreach (var collider in colliders) collider.enabled = !IsCollected;
        // Apples are eaten head-down; controller rays are reserved for UI (GameMenu) and never target apples.
        if (rayInteractable != null) rayInteractable.enabled = false;
        if (poopVisual != null) poopVisual.SetActive(showPoop);

        if (!playTransitionSound || !justCollected || eatingAudioSource == null) return;
        AudioClip outcomeSound = null;
        if (IsPoop)
        {
            if (showPoop) outcomeSound = appleFailureSound;
        }
        else
        {
            outcomeSound = appleSuccessSound;
        }
        if (outcomeSound != null) eatingAudioSource.PlayOneShot(outcomeSound);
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
