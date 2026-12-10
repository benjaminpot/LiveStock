using UnityEngine;

/// <summary>
/// Spawns a few local, non-networked sheep that wander inside this object's box (X/Z size, centred here) so
/// players have something to watch in the Menu and Lobby. Every peer simulates its own copies; nothing is synced.
/// Use AmbientNPC_sheep: the in-game NPC sheep without networking/AI, so its SheepNpcMotionPlayer and
/// SheepRandomMotionDirector play the same random head/hands motion groups on top of the idle/walk base layer.
/// </summary>
[DisallowMultipleComponent]
public sealed class AmbientSheepFlock : MonoBehaviour
{
    [SerializeField, Tooltip("AmbientNPC_sheep (Animator base layer needs 'idle' and 'walk_forward' states).")]
    GameObject sheepPrefab;
    [SerializeField, Range(0, 12)] int count = 3;
    [SerializeField, Tooltip("Wander area (X/Z, metres) around this object.")]
    Vector2 areaSize = new(20f, 20f);
    [SerializeField, Tooltip("Spawn points closer than this to the player spawn are skipped.")]
    float keepClearOf = 2.5f;
    [SerializeField] Transform keepClearPoint;

    void Start()
    {
        if (sheepPrefab == null) return;
        var physics = gameObject.scene.GetPhysicsScene();
        // Skins are drawn with the same per-skin NPC weights as the in-game NPCs.
        var catalog = LiveStock.Skins.SheepSkinCatalog.Load();
        float[] weights = catalog != null ? catalog.ResolveNpcWeights(null, this) : null;
        var skinRandom = new System.Random();
        for (int i = 0; i < count; i++)
        {
            if (!TryFindSpot(physics, out var spot)) continue;
            var sheep = Instantiate(sheepPrefab, spot, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f), transform);
            sheep.name = $"Ambient Sheep {i + 1}";
            if (catalog != null && sheep.TryGetComponent<LiveStock.Skins.SheepSkinApplier>(out var skin))
                skin.Apply(catalog.PickWeighted(skinRandom, weights));
            var wander = sheep.AddComponent<AmbientWanderingSheep>();
            wander.Init(this);
        }
    }

    /// <summary>A random point inside the area with ground under it and room around it.</summary>
    public bool TryFindSpot(PhysicsScene physics, out Vector3 spot)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            var local = new Vector3(Random.Range(-.5f, .5f) * areaSize.x, 0f, Random.Range(-.5f, .5f) * areaSize.y);
            var candidate = transform.position + local;
            if (keepClearPoint != null && Vector3.Distance(Flat(candidate), Flat(keepClearPoint.position)) < keepClearOf)
                continue;
            if (!AmbientWanderingSheep.TryGround(physics, candidate, out spot)) continue;
            if (physics.OverlapSphere(spot + Vector3.up * .6f, .45f, new Collider[1], ~0, QueryTriggerInteraction.Ignore) > 0)
                continue;
            return true;
        }
        spot = default;
        return false;
    }

    public bool Contains(Vector3 point)
    {
        var d = point - transform.position;
        return Mathf.Abs(d.x) <= areaSize.x * .5f && Mathf.Abs(d.z) <= areaSize.y * .5f;
    }

    public Vector3 Center => transform.position;

    static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(.4f, 1f, .4f, .6f);
        Gizmos.DrawWireCube(transform.position + Vector3.up * .5f, new Vector3(areaSize.x, 1f, areaSize.y));
    }
}

/// <summary>Idle / walk loop for one ambient sheep: picks a heading, walks, turns away from obstacles and edges.</summary>
public sealed class AmbientWanderingSheep : MonoBehaviour
{
    const float WalkSpeed = .55f;
    const float TurnSpeed = 90f;
    const float LookAhead = 1.2f;
    static readonly int Idle = Animator.StringToHash("idle");
    static readonly int Walk = Animator.StringToHash("walk_forward");

    AmbientSheepFlock flock;
    Animator animator;
    PhysicsScene physics;
    readonly RaycastHit[] hits = new RaycastHit[8];
    float stateUntil;
    bool walking;
    float targetYaw;

    public void Init(AmbientSheepFlock owner)
    {
        flock = owner;
        physics = gameObject.scene.GetPhysicsScene();
        animator = GetComponentInChildren<Animator>();
        if (animator != null) animator.applyRootMotion = false;
        // The player model hides head parts from its own VR camera; ambient sheep show everything.
        int defaultLayer = LayerMask.NameToLayer("Default");
        foreach (var t in GetComponentsInChildren<Transform>(true)) t.gameObject.layer = defaultLayer;
        // No colliders/physics on a decorative sheep: players walk through it and it never blocks rays.
        foreach (var c in GetComponentsInChildren<Collider>(true)) Destroy(c);
        targetYaw = transform.eulerAngles.y;
        SetWalking(false, Random.Range(.5f, 3f));
    }

    void SetWalking(bool walk, float seconds)
    {
        walking = walk;
        stateUntil = Time.time + seconds;
        if (animator != null && animator.runtimeAnimatorController != null)
            animator.CrossFadeInFixedTime(walk ? Walk : Idle, .25f, 0);
    }

    void Update()
    {
        if (flock == null) return;
        if (Time.time >= stateUntil)
        {
            if (walking) SetWalking(false, Random.Range(2f, 5f));
            else
            {
                targetYaw = PickHeading();
                SetWalking(true, Random.Range(3f, 7f));
            }
        }

        var yaw = Mathf.MoveTowardsAngle(transform.eulerAngles.y, targetYaw, TurnSpeed * Time.deltaTime);
        transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        if (!walking) return;
        // Turn in place first, then walk.
        if (Mathf.Abs(Mathf.DeltaAngle(yaw, targetYaw)) > 25f) return;

        if (!IsClear(transform.forward))
        {
            targetYaw = PickHeading();
            return;
        }
        var next = transform.position + transform.forward * (WalkSpeed * Time.deltaTime);
        if (TryGround(physics, next, out var grounded)) transform.position = grounded;
        else targetYaw = PickHeading();
    }

    /// <summary>A heading that stays in the area and is not blocked; leans toward the area centre near its edge.</summary>
    float PickHeading()
    {
        for (int i = 0; i < 12; i++)
        {
            float yaw = Random.Range(0f, 360f);
            var dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            if (IsClear(dir)) return yaw;
        }
        var toCenter = flock.Center - transform.position;
        toCenter.y = 0f;
        return toCenter.sqrMagnitude > .01f ? Quaternion.LookRotation(toCenter).eulerAngles.y : transform.eulerAngles.y + 180f;
    }

    bool IsClear(Vector3 dir)
    {
        var ahead = transform.position + dir * LookAhead;
        if (!flock.Contains(ahead)) return false;
        var origin = transform.position + Vector3.up * .5f;
        int n = physics.SphereCast(origin, .3f, dir, hits, LookAhead, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (!hits[i].collider.transform.IsChildOf(transform)) return false;
        return TryGround(physics, ahead, out _);
    }

    /// <summary>Snaps a point to the walkable ground below it (within a short step), or fails over a gap.</summary>
    public static bool TryGround(PhysicsScene physics, Vector3 point, out Vector3 ground)
    {
        var buffer = new RaycastHit[4];
        int n = physics.Raycast(point + Vector3.up * 1.5f, Vector3.down, buffer, 3f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.NegativeInfinity;
        ground = point;
        for (int i = 0; i < n; i++)
        {
            if (buffer[i].normal.y < .7f) continue; // walls / slopes
            if (buffer[i].point.y > point.y + .35f) continue; // too high a step
            if (buffer[i].point.y > best) { best = buffer[i].point.y; ground = buffer[i].point; }
        }
        return best > float.NegativeInfinity;
    }
}
