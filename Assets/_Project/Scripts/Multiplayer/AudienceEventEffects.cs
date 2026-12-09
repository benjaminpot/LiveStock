using System.Collections.Generic;
using Fusion;
using LiveStock.Multiplayer;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// <summary>
/// Per-frame side of the audience events, on every peer: poop rain and giant NPCs are drawn locally from
/// <see cref="NetworkWorld"/>'s replicated timers (the Server draws them too, so the CCTV feeds show them),
/// and the Server doubles NPC NavMeshAgent speed during the frenzy.
/// </summary>
public sealed class AudienceEventEffects : MonoBehaviour
{
    // The Server's CCTV can look anywhere, so it rains across the whole NavMesh; a VR headset only needs the rain
    // around its own player, which keeps the draw count low enough for standalone headsets.
    const int ServerPoopCount = 260;
    const int ClientPoopCount = 70;
    const float ClientRainRadius = 12f;
    const float RainHeight = 18f;
    const float FallSpeed = 9f;
    const float PoopSize = 0.45f;
    const float GroundLinger = 0.6f;
    const float GiantLerpSpeed = 3f;
    const float NpcRefreshSeconds = 1f;

    static AudienceEventEffects instance;

    sealed class Poop
    {
        public Transform transform;
        public Vector3 spin;
        public float groundY;
        public float landedAt = -1f;
    }

    sealed class RunnerState
    {
        public Scene scene;
        public Transform rainRoot;
        public readonly List<Poop> poops = new();
        public float poopScale;
        public readonly List<NetworkNpcAuthorityGate> npcs = new();
        public float nextNpcRefresh;
        public bool frenzyApplied;
    }

    readonly Dictionary<NetworkRunner, RunnerState> states = new();
    readonly Dictionary<Transform, Vector3> npcBaseScales = new();
    readonly Dictionary<NavMeshAgent, (float speed, float acceleration, float angular)> agentDefaults = new();
    readonly List<NetworkRunner> staleRunners = new();

    // Whole-NavMesh sampling for the Server rain: triangle vertices and cumulative areas.
    Vector3[] navVertices;
    int[] navIndices;
    float[] navAreas;
    int navSceneHandle = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (instance != null) return;
        var go = new GameObject(nameof(AudienceEventEffects)) { hideFlags = HideFlags.HideInHierarchy };
        DontDestroyOnLoad(go);
        instance = go.AddComponent<AudienceEventEffects>();
    }

    void Update()
    {
        staleRunners.Clear();
        foreach (var pair in states)
            if (pair.Key == null || !pair.Key.IsRunning) staleRunners.Add(pair.Key);
        foreach (var runner in staleRunners) Release(runner);

        foreach (var runner in NetworkRunner.Instances)
        {
            if (runner == null || !runner.IsRunning) continue;
            var world = NetworkWorld.For(runner);
            var marker = FlowSceneMarker.For(runner);
            if (world == null || world.Object == null || !world.Object.IsValid || marker == null || marker.Stage != 2)
            {
                if (states.ContainsKey(runner)) Release(runner);
                continue;
            }
            if (!states.TryGetValue(runner, out var state) || state.scene != marker.gameObject.scene)
            {
                if (state != null) Release(runner);
                state = new RunnerState { scene = marker.gameObject.scene };
                states[runner] = state;
            }
            UpdateRain(runner, world, state);
            UpdateNpcs(runner, world, state);
        }
    }

    // ------------------------------------------------------------------ poop rain

    void UpdateRain(NetworkRunner runner, NetworkWorld world, RunnerState state)
    {
        bool active = world.PoopRainActive;
        if (!active && state.poops.Count == 0) return;
        if (active && state.poops.Count == 0 && !BuildRain(runner, state)) return;

        bool server = runner.IsServer;
        var eye = server ? null : Camera.main;
        float dt = Time.deltaTime;
        float now = Time.time;
        bool anyVisible = false;
        foreach (var poop in state.poops)
        {
            if (poop.transform == null) continue;
            var go = poop.transform.gameObject;
            if (!go.activeSelf)
            {
                if (!active) continue;
                Respawn(poop, server, eye, true);
                go.SetActive(true);
            }
            anyVisible = true;
            if (poop.landedAt >= 0f)
            {
                if (now - poop.landedAt < GroundLinger) continue;
                if (active) Respawn(poop, server, eye, false);
                else { go.SetActive(false); continue; }
            }
            var position = poop.transform.position;
            position.y -= FallSpeed * dt;
            poop.transform.Rotate(poop.spin * dt, Space.Self);
            if (position.y <= poop.groundY)
            {
                position.y = poop.groundY;
                poop.landedAt = now;
            }
            poop.transform.position = position;
        }
        if (!active && !anyVisible) DestroyRain(state);
    }

    bool BuildRain(NetworkRunner runner, RunnerState state)
    {
        var template = FindPoopTemplate(state.scene);
        if (template == null) return false;
        if (runner.IsServer && !EnsureNavMeshSampling(state.scene)) return false;

        var root = new GameObject("Audience Poop Rain");
        SceneManager.MoveGameObjectToScene(root, state.scene);
        state.rainRoot = root.transform;
        int count = runner.IsServer ? ServerPoopCount : ClientPoopCount;
        for (int i = 0; i < count; i++)
        {
            var clone = Instantiate(template, root.transform);
            clone.name = "Poop";
            foreach (var component in clone.GetComponentsInChildren<Component>(true))
                if (component is Collider || component is MonoBehaviour) Destroy(component);
            if (i == 0)
            {
                // Size the drops from the first clone's real bounds, whatever scale the apple prefab uses.
                clone.transform.localScale = Vector3.one;
                clone.SetActive(true);
                float size = 0f;
                foreach (var r in clone.GetComponentsInChildren<Renderer>(true)) size = Mathf.Max(size, r.bounds.size.magnitude);
                state.poopScale = size > 0.001f ? PoopSize / size : 1f;
            }
            clone.transform.localScale = Vector3.one * state.poopScale;
            clone.SetActive(false);
            state.poops.Add(new Poop {
                transform = clone.transform,
                spin = Random.onUnitSphere * Random.Range(60f, 240f)
            });
        }
        return true;
    }

    static GameObject FindPoopTemplate(Scene scene)
    {
        foreach (var root in scene.GetRootGameObjects())
            foreach (var apple in root.GetComponentsInChildren<FruitPickup>(true))
                if (apple.PoopVisualTemplate != null) return apple.PoopVisualTemplate;
        // Apples are network objects and may live outside the map scene on some peers.
        foreach (var apple in FindObjectsByType<FruitPickup>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (apple.PoopVisualTemplate != null) return apple.PoopVisualTemplate;
        return null;
    }

    void Respawn(Poop poop, bool server, Camera eye, bool firstDrop)
    {
        Vector3 ground;
        if (server || eye == null)
        {
            if (!SampleNavMesh(out ground)) ground = Vector3.zero;
        }
        else
        {
            Vector2 offset = Random.insideUnitCircle * ClientRainRadius;
            Vector3 guess = eye.transform.position + new Vector3(offset.x, -1.5f, offset.y);
            ground = NavMesh.SamplePosition(guess, out var hit, 4f, NavMesh.AllAreas) ? hit.position : guess;
        }
        poop.groundY = ground.y + 0.05f;
        poop.landedAt = -1f;
        // The first wave starts at random heights so the rain does not arrive as one sheet.
        float height = firstDrop ? Random.Range(2f, RainHeight) : RainHeight + Random.Range(0f, 4f);
        poop.transform.SetPositionAndRotation(ground + Vector3.up * height, Random.rotation);
    }

    bool EnsureNavMeshSampling(Scene scene)
    {
        if (navSceneHandle == scene.handle && navAreas != null && navAreas.Length > 0) return true;
        var triangulation = NavMesh.CalculateTriangulation();
        navVertices = triangulation.vertices;
        navIndices = triangulation.indices;
        int triangles = navIndices.Length / 3;
        if (triangles == 0) return false;
        navAreas = new float[triangles];
        float total = 0f;
        for (int t = 0; t < triangles; t++)
        {
            Vector3 a = navVertices[navIndices[t * 3]], b = navVertices[navIndices[t * 3 + 1]], c = navVertices[navIndices[t * 3 + 2]];
            total += Vector3.Cross(b - a, c - a).magnitude * .5f;
            navAreas[t] = total;
        }
        navSceneHandle = scene.handle;
        return true;
    }

    bool SampleNavMesh(out Vector3 point)
    {
        point = default;
        if (navAreas == null || navAreas.Length == 0) return false;
        float pick = Random.value * navAreas[navAreas.Length - 1];
        int lo = 0, hi = navAreas.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (navAreas[mid] < pick) lo = mid + 1; else hi = mid;
        }
        Vector3 a = navVertices[navIndices[lo * 3]], b = navVertices[navIndices[lo * 3 + 1]], c = navVertices[navIndices[lo * 3 + 2]];
        float u = Random.value, v = Random.value;
        if (u + v > 1f) { u = 1f - u; v = 1f - v; }
        point = a + (b - a) * u + (c - a) * v;
        return true;
    }

    static void DestroyRain(RunnerState state)
    {
        if (state.rainRoot != null) Destroy(state.rainRoot.gameObject);
        state.rainRoot = null;
        state.poops.Clear();
    }

    // ------------------------------------------------------------------ NPC frenzy and giants

    void UpdateNpcs(NetworkRunner runner, NetworkWorld world, RunnerState state)
    {
        bool giant = world.GiantNpcActive;
        bool frenzy = runner.IsServer && world.NpcFrenzyActive;
        bool scaling = giant || npcBaseScales.Count > 0;
        if (!scaling && !frenzy && !state.frenzyApplied) return;

        if (Time.unscaledTime >= state.nextNpcRefresh)
        {
            state.nextNpcRefresh = Time.unscaledTime + NpcRefreshSeconds;
            state.npcs.Clear();
            foreach (var gate in FindObjectsByType<NetworkNpcAuthorityGate>(FindObjectsSortMode.None))
                if (gate != null && gate.Object != null && gate.Object.IsValid && gate.Runner == runner) state.npcs.Add(gate);
        }

        float t = 1f - Mathf.Exp(-GiantLerpSpeed * Time.deltaTime);
        foreach (var npc in state.npcs)
        {
            if (npc == null) continue;
            if (scaling) ScaleNpc(npc, world, giant, t);
            if (runner.IsServer && (frenzy || state.frenzyApplied)) ApplyFrenzy(npc, frenzy);
        }
        state.frenzyApplied = frenzy;
        if (!giant) PruneScales();
    }

    /// <summary>Eases the NPC toward double size while it is in the giant half, and back to its own size after.</summary>
    void ScaleNpc(NetworkNpcAuthorityGate npc, NetworkWorld world, bool giant, float t)
    {
        var transform = npc.transform;
        if (!npcBaseScales.TryGetValue(transform, out var baseScale))
        {
            if (!giant) return;
            baseScale = transform.localScale;
            npcBaseScales[transform] = baseScale;
        }
        Vector3 target = giant && world.IsGiantNpc(npc.Object) ? baseScale * AudienceEvents.GiantNpcScale : baseScale;
        transform.localScale = Vector3.Lerp(transform.localScale, target, t);
        if (!giant && (transform.localScale - baseScale).sqrMagnitude < 0.0001f)
        {
            transform.localScale = baseScale;
            npcBaseScales.Remove(transform);
        }
    }

    void ApplyFrenzy(NetworkNpcAuthorityGate npc, bool on)
    {
        if (!npc.TryGetComponent<NavMeshAgent>(out var agent)) return;
        if (on)
        {
            if (agentDefaults.ContainsKey(agent)) return;
            agentDefaults[agent] = (agent.speed, agent.acceleration, agent.angularSpeed);
            agent.speed *= AudienceEvents.NpcFrenzyMultiplier;
            agent.acceleration *= AudienceEvents.NpcFrenzyMultiplier;
            agent.angularSpeed *= AudienceEvents.NpcFrenzyMultiplier;
        }
        else if (agentDefaults.Remove(agent, out var defaults))
        {
            agent.speed = defaults.speed;
            agent.acceleration = defaults.acceleration;
            agent.angularSpeed = defaults.angular;
        }
    }

    void PruneScales()
    {
        if (npcBaseScales.Count == 0) return;
        var dead = new List<Transform>();
        foreach (var key in npcBaseScales.Keys) if (key == null) dead.Add(key);
        foreach (var key in dead) npcBaseScales.Remove(key);
    }

    void Release(NetworkRunner runner)
    {
        // A destroyed runner is still a valid dictionary key (Unity null is not a null reference).
        if (states.TryGetValue(runner, out var state)) DestroyRain(state);
        states.Remove(runner);
        foreach (var pair in agentDefaults)
            if (pair.Key != null)
            {
                pair.Key.speed = pair.Value.speed;
                pair.Key.acceleration = pair.Value.acceleration;
                pair.Key.angularSpeed = pair.Value.angular;
            }
        agentDefaults.Clear();
        foreach (var pair in npcBaseScales) if (pair.Key != null) pair.Key.localScale = pair.Value;
        npcBaseScales.Clear();
    }
}
