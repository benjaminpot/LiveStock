using System;
using System.Collections;
using System.Collections.Generic;
using Fusion;
using LiveStock.Config;
using UnityEngine;
using UnityEngine.AI;

namespace LiveStock.Multiplayer
{
    /// <summary>
    /// 場景載入後由伺服器隨機生成 NPC 與蘋果；客戶端由 Fusion 接收結果。
    /// 蘋果透過 NetworkWorld.SpawnObject 生成，才會被吃蘋果／收集判定與換場清除追蹤。
    /// </summary>
    [AddComponentMenu("LiveStock/Random Spawner (NPC + Apples)")]
    public class RandomNPCSpawner : MonoBehaviour
    {
        public enum SpawnArea
        {
            [Tooltip("以生成器為中心的矩形範圍。")] Box,
            [Tooltip("整張已烘焙的 NavMesh，依面積平均分布；地圖改了要重新烘焙。")] WholeNavMesh,
        }

        [Serializable]
        public class NPCGroup
        {
            public NetworkObject Prefab;
            [Min(0)] public int MinCount = 3, MaxCount = 5;
        }

        [Header("生成範圍（NPC 與蘋果共用）")]
        [Tooltip("Box：只在下面的矩形範圍；WholeNavMesh：整張地圖可走的地方。")]
        public SpawnArea Area = SpawnArea.Box;
        [Tooltip("Box 模式：以生成器為中心的矩形範圍，單位為公尺；跟隨 Y 軸旋轉。")]
        public Vector2 AreaSize = new(10, 10);
        [Min(0), Tooltip("與玩家出生點（FlowSceneMarker.VRSpawnPoint）保持的水平距離，避免一進場就貼著 NPC 或蘋果。")]
        public float SpawnPointClearRadius = 3f;
        public bool SnapToGround = true;
        public LayerMask GroundLayers = 1; // 預設 Default；建議另外建立 Ground Layer。
        [Min(0.1f)] public float GroundRayHeight = 20;

        [Header("NPC")]
        public NPCGroup[] Groups = Array.Empty<NPCGroup>();
        [Min(0)] public float MinimumSpacing = 1.5f;
        [Min(1)] public int AttemptsPerNPC = 30;
        [Tooltip("Maximum generated network NPCs for this spawner.")]
        [Min(1)] public int MaxNetworkedNPCs = 12;
        [SerializeField, Min(1), Tooltip("Spread spawning across rendered frames to limit setup spikes.")]
        private int spawnPerFrame = 4;
        [Tooltip("NPC 位置的亂數種子。0 每次不同，其他值可重現相同隨機排列。")]
        public int Seed;
        public float HeightOffset;
        [Tooltip("NPC 外觀權重覆寫，格式 white:55, cream:25, dark:12。空白 = 用各 SheepSkin asset 的 NpcWeight。" +
            "server_config.yml 的 npc.skinWeights 優先。")]
        public string SkinWeights = "";

        [Header("蘋果")]
        [Tooltip("已註冊在 Fusion prefab table、帶有 FruitPickup 的蘋果 prefab。留空則不生成蘋果。")]
        public NetworkObject ApplePrefab;
        [Min(0), Tooltip("每回合生成的蘋果總數。0 = 不生成。")]
        public int TotalApples;
        [Min(0), Tooltip("其中真蘋果的數量，其餘是吃了會變大便的假蘋果。" +
            "至少會保留 NetworkWorld.RequiredFruitCount 顆真蘋果，否則無法過關。")]
        public int RealApples;
        [Min(0), Tooltip("蘋果彼此之間的最小水平距離，讓蘋果散布在地圖各處。")]
        public float AppleMinimumSpacing = 6f;
        [Tooltip("蘋果中心離地高度。")]
        public float AppleHeightOffset = 0.25f;
        [Tooltip("蘋果位置的亂數種子。建議 0，每回合位置都不同。")]
        public int AppleSeed;

        readonly List<NetworkObject> spawned = new();
        readonly List<NetworkObject> spawnedApples = new();
        readonly List<Vector3> positions = new();
        readonly List<Vector3> applePositions = new();
        NetworkRunner owner;
        Coroutine pendingSpawn;
        AnimalWaypoint[] waypoints;
        // WholeNavMesh 模式的取樣資料：每個三角形的頂點與累計面積。
        Vector3[] navVertices;
        int[] navIndices;
        int[] navAreas;
        float[] navCumulativeArea;
        bool hasClearPoint;
        Vector3 clearPoint;

        // 只計算仍存在的網路 NPC，方便 Inspector 與測試工具查詢。
        public int AliveCount => spawned.FindAll(npc => npc != null && npc.IsValid).Count;
        public int AppleCount => spawnedApples.FindAll(apple => apple != null && apple.IsValid).Count;
        public bool IsSpawning => pendingSpawn != null;

        [ContextMenu("NPC/Clear Generated (Server)")]
        public void ClearGenerated()
        {
            if (owner == null || !owner.IsRunning || !owner.IsServer) return;
            if (pendingSpawn != null) StopCoroutine(pendingSpawn);
            pendingSpawn = null;
            foreach (var obj in spawned)
                if (obj != null && obj.IsValid) owner.Despawn(obj);
            foreach (var obj in spawnedApples)
                if (obj != null && obj.IsValid) owner.Despawn(obj);
            spawned.Clear();
            spawnedApples.Clear();
            positions.Clear();
            applePositions.Clear();
        }

        [ContextMenu("NPC/Respawn Generated (Server)")]
        public void RespawnGenerated()
        {
            if (owner == null || !owner.IsRunning || !owner.IsServer) return;
            var runner = owner;
            ClearGenerated();
            owner = null; // 解除「只生成一次」的保護，再依目前參數生成。
            RequestSpawn(runner);
        }

        // MapNetworkSetup.StartGameplay calls this after the Server enters Running.
        public static void SpawnFor(NetworkRunner runner)
        {
            if (!runner.IsServer || runner.SceneManager is not NetworkSceneManagerDefault manager) return;
            foreach (var root in manager.MainRunnerScene.GetRootGameObjects())
                foreach (var spawner in root.GetComponentsInChildren<RandomNPCSpawner>(true))
                    if (spawner.isActiveAndEnabled) spawner.RequestSpawn(runner);
        }

        void RequestSpawn(NetworkRunner runner)
        {
            if (owner != null || pendingSpawn != null)
                return;
            owner = runner;
            var scene = ((NetworkSceneManagerDefault)runner.SceneManager).MainRunnerScene;
            var scoped = new List<AnimalWaypoint>();
            foreach (var root in scene.GetRootGameObjects()) scoped.AddRange(root.GetComponentsInChildren<AnimalWaypoint>(true));
            waypoints = scoped.ToArray();
            pendingSpawn = StartCoroutine(SpawnAfterPhysicsReady(runner));
        }

        IEnumerator SpawnAfterPhysicsReady(NetworkRunner runner)
        {
            // Multi-Peer's new scene needs a physics update before ground queries.
            yield return new WaitForFixedUpdate();
            if (runner == null || !runner.IsRunning || !runner.IsServer) { pendingSpawn = null; yield break; }

            PrepareArea(runner);
            // 蘋果先放：數量少且影響過關，NPC 再避開蘋果位置。
            SpawnApples(runner);

            // server_config.yml 可覆寫下列 Inspector 值；沒寫的欄位維持原值。
            int seed = ServerConfig.Int(ServerConfigKeys.NpcSeed, Seed);
            float spacing = ServerConfig.Float(ServerConfigKeys.NpcMinSpacing, MinimumSpacing, 0f, 50f);
            int perFrame = ServerConfig.Int(ServerConfigKeys.NpcSpawnPerFrame, spawnPerFrame, 1, 200);
            int maxNetworked = ServerConfig.Int(ServerConfigKeys.NpcMaxNetworked, MaxNetworkedNPCs, 1, 200);

            var random = seed == 0 ? new System.Random() : new System.Random(seed);
            int[] counts = PlanGroupCounts(random, maxNetworked);
            // 外觀用獨立的亂數，改權重不會打亂 NPC 位置；固定 seed 時外觀也可重現。
            var skinCatalog = LiveStock.Skins.SheepSkinCatalog.Load();
            var skinRandom = seed == 0 ? new System.Random() : new System.Random(unchecked(seed * 31 + 7));
            float[] skinWeights = skinCatalog != null
                ? skinCatalog.ResolveNpcWeights(ServerConfig.String(ServerConfigKeys.NpcSkinWeights, SkinWeights), this)
                : null;
            int batch = 0;
            for (int g = 0; g < Groups.Length; g++)
            {
                var group = Groups[g];
                int count = counts[g];
                if (group == null || group.Prefab == null || count <= 0) continue;
                var agent = group.Prefab.GetComponent<NavMeshAgent>();
                int made = 0;
                for (int i = 0; i < count; i++)
                {
                    if (runner == null || !runner.IsRunning) { pendingSpawn = null; yield break; }
                    if (!TryPosition(random, agent, HeightOffset, spacing, positions, out var position)) continue;
                    var rotation = Quaternion.Euler(0, (float)random.NextDouble() * 360, 0);
                    int skin = skinCatalog != null ? skinCatalog.PickWeighted(skinRandom, skinWeights) : 0;
                    var npc = runner.Spawn(group.Prefab, position, rotation, onBeforeSpawned: (r, obj) =>
                    {
                        if (skinCatalog != null && obj.TryGetComponent<LiveStock.Skins.SheepSkinSync>(out var sheepSkin))
                            sheepSkin.SetSkinAsServer(skin);
                        var animal = obj.GetComponent<AnimalNPC>();
                        if (animal != null)
                        {
                            animal.waypoints = waypoints;
                            ApplyNpcConfig(animal);
                        }
                    });
                    if (npc == null) continue;
                    spawned.Add(npc);
                    positions.Add(position);
                    made++;
                    if (++batch >= perFrame) { batch = 0; yield return null; }
                }
                if (made < count) Debug.LogWarning($"{name}: {group.Prefab.name} 生成 {made}/{count}；請加大範圍或檢查地面 Layer／NavMesh。", this);
            }

            int aliveCount = AliveCount;
            if (aliveCount > 0 || AppleCount > 0)
                Debug.Log($"[RandomNPCSpawner] '{runner.name}' generated {aliveCount} network NPCs and {AppleCount} apples ({Area}).", this);
            else
                owner = null; // A later explicit spawn request may retry after navigation is corrected.
            pendingSpawn = null;
        }

        /// <summary>
        /// 每個 Group 要生成幾隻。npc.count 有設定時，總數固定為該值並隨機分配到各 Group；
        /// 否則照各 Group 的 Min/Max 隨機。兩者都不超過 maxNetworked。
        /// </summary>
        int[] PlanGroupCounts(System.Random random, int maxNetworked)
        {
            var counts = new int[Groups.Length];
            var valid = new List<int>();
            for (int g = 0; g < Groups.Length; g++)
                if (Groups[g] != null && Groups[g].Prefab != null) valid.Add(g);
            if (valid.Count == 0) return counts;

            int remaining = Mathf.Clamp(maxNetworked, 1, 200);
            int total = ServerConfig.Int(ServerConfigKeys.NpcCount, -1, -1, 200);
            if (total >= 0)
            {
                if (total > remaining)
                    Debug.LogWarning($"{name}: npc.count {total} 超過 npc.maxNetworked {remaining}，只生成 {remaining} 隻。", this);
                for (int i = Mathf.Min(total, remaining); i > 0; i--) counts[valid[random.Next(valid.Count)]]++;
                return counts;
            }
            foreach (int g in valid)
            {
                int min = Mathf.Clamp(Groups[g].MinCount, 0, 200);
                int max = Mathf.Clamp(Groups[g].MaxCount, min, 200);
                counts[g] = Mathf.Min(random.Next(min, max + 1), remaining);
                remaining -= counts[g];
            }
            return counts;
        }

        /// <summary>生成前套用 NPC 行為參數；沒設定的欄位維持 prefab 上的值。</summary>
        static void ApplyNpcConfig(AnimalNPC animal)
        {
            animal.thinkInterval = ServerConfig.Float(ServerConfigKeys.NpcThinkInterval, animal.thinkInterval, 0.1f, 60f);
            animal.hungerIncreasePerSecond = ServerConfig.Float(ServerConfigKeys.NpcHungerPerSecond, animal.hungerIncreasePerSecond, 0f, 100f);
            animal.thirstIncreasePerSecond = ServerConfig.Float(ServerConfigKeys.NpcThirstPerSecond, animal.thirstIncreasePerSecond, 0f, 100f);
        }

        /// <summary>Server：在範圍內散布蘋果，並秘密指定哪些是假蘋果（不會同步給 Client）。</summary>
        void SpawnApples(NetworkRunner runner)
        {
            int totalApples = ServerConfig.Int(ServerConfigKeys.ApplesTotal, TotalApples, 0, 64);
            int realApples = ServerConfig.Int(ServerConfigKeys.ApplesReal, RealApples, 0, 64);
            float appleSpacing = ServerConfig.Float(ServerConfigKeys.ApplesMinSpacing, AppleMinimumSpacing, 0f, 100f);
            int appleSeed = ServerConfig.Int(ServerConfigKeys.ApplesSeed, AppleSeed);
            if (ApplePrefab == null || totalApples <= 0) return;
            var world = NetworkWorld.For(runner);
            if (world == null || !world.Object.HasStateAuthority)
            {
                Debug.LogWarning($"{name}: 找不到 NetworkWorld，略過蘋果生成。", this);
                return;
            }
            if (!ApplePrefab.TryGetComponent<FruitPickup>(out _))
                Debug.LogWarning($"{name}: ApplePrefab 沒有 FruitPickup，生成後無法被吃。", this);

            var random = appleSeed == 0 ? new System.Random() : new System.Random(appleSeed);
            int total = Mathf.Clamp(totalApples, 0, 64);
            var apples = new List<FruitPickup>(total);
            for (int i = 0; i < total; i++)
            {
                // 間距太大放不下時逐步放寬，盡量把指定數量都放出來。
                Vector3 position = default;
                bool found = false;
                for (float spacing = appleSpacing; !found && spacing >= 0.5f; spacing *= 0.5f)
                    found = TryPosition(random, null, AppleHeightOffset, spacing, applePositions, out position);
                if (!found) continue;

                var rotation = Quaternion.Euler(0, (float)random.NextDouble() * 360, 0);
                var obj = world.SpawnObject(ApplePrefab, position, rotation);
                if (obj == null) continue;
                spawnedApples.Add(obj);
                applePositions.Add(position);
                positions.Add(position); // NPC 也避開蘋果。
                if (obj.TryGetComponent<FruitPickup>(out var apple)) apples.Add(apple);
            }
            if (apples.Count < total)
                Debug.LogWarning($"{name}: 蘋果只生成 {apples.Count}/{total} 顆；請檢查 NavMesh 或範圍。", this);

            AssignFakeApples(apples, world.RequiredFruitCount, realApples, random);
        }

        void AssignFakeApples(List<FruitPickup> apples, int requiredReal, int realApples, System.Random random)
        {
            int real = Mathf.Clamp(Mathf.Max(realApples, requiredReal), 0, apples.Count);
            if (real > realApples)
                Debug.LogWarning($"{name}: 真蘋果設定 {realApples} 顆少於過關需要的 {requiredReal} 顆，已自動改為 {real} 顆。", this);
            if (real < requiredReal)
                Debug.LogWarning($"{name}: 只生成 {apples.Count} 顆蘋果，少於過關需要的 {requiredReal} 顆真蘋果。", this);

            for (int i = apples.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (apples[i], apples[j]) = (apples[j], apples[i]);
            }
            for (int i = 0; i < apples.Count; i++) apples[i].SetFakeAsServer(i >= real);
        }

        void PrepareArea(NetworkRunner runner)
        {
            var marker = FlowSceneMarker.For(runner);
            hasClearPoint = marker != null && marker.VRSpawnPoint != null;
            if (hasClearPoint) clearPoint = marker.VRSpawnPoint.position;

            navVertices = null;
            navIndices = null;
            navAreas = null;
            navCumulativeArea = null;
            if (Area != SpawnArea.WholeNavMesh) return;

            var triangulation = NavMesh.CalculateTriangulation();
            int triangles = triangulation.indices.Length / 3;
            if (triangles == 0)
            {
                Debug.LogWarning($"{name}: 場景沒有 NavMesh，WholeNavMesh 模式改用 Box 範圍。", this);
                return;
            }
            navVertices = triangulation.vertices;
            navIndices = triangulation.indices;
            navAreas = triangulation.areas;
            navCumulativeArea = new float[triangles];
            float sum = 0f;
            for (int t = 0; t < triangles; t++)
            {
                Vector3 a = navVertices[navIndices[t * 3]], b = navVertices[navIndices[t * 3 + 1]], c = navVertices[navIndices[t * 3 + 2]];
                sum += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                navCumulativeArea[t] = sum;
            }
        }

        /// <summary>依目前範圍模式抽一個候選點（尚未貼地、尚未檢查間距）。</summary>
        bool TrySampleCandidate(System.Random random, int areaMask, out Vector3 position)
        {
            if (navCumulativeArea != null)
            {
                float roll = (float)random.NextDouble() * navCumulativeArea[^1];
                int t = Array.BinarySearch(navCumulativeArea, roll);
                if (t < 0) t = ~t;
                t = Mathf.Clamp(t, 0, navCumulativeArea.Length - 1);
                if ((areaMask & (1 << navAreas[t])) == 0) { position = default; return false; }

                // 三角形內均勻取點。
                float u = (float)random.NextDouble(), v = (float)random.NextDouble();
                if (u + v > 1f) { u = 1f - u; v = 1f - v; }
                Vector3 a = navVertices[navIndices[t * 3]], b = navVertices[navIndices[t * 3 + 1]], c = navVertices[navIndices[t * 3 + 2]];
                position = a + (b - a) * u + (c - a) * v;
                return true;
            }

            // 只採用位置與 Y 軸角度，縮放和傾斜不改變生成區域。
            var offset = new Vector3(((float)random.NextDouble() - .5f) * Mathf.Abs(AreaSize.x),
                0, ((float)random.NextDouble() - .5f) * Mathf.Abs(AreaSize.y));
            position = transform.position + Quaternion.Euler(0, transform.eulerAngles.y, 0) * offset;
            return true;
        }

        bool TryPosition(System.Random random, NavMeshAgent agent, float heightOffset, float spacing,
            List<Vector3> spacedFrom, out Vector3 position)
        {
            int areaMask = agent != null ? agent.areaMask : NavMesh.AllAreas;
            for (int attempt = 0; attempt < Mathf.Clamp(AttemptsPerNPC, 1, 100); attempt++)
            {
                if (!TrySampleCandidate(random, areaMask, out position)) continue;
                bool onNavMesh = navCumulativeArea != null;
                if (SnapToGround)
                {
                    // NavMesh 取樣點本身就在地面附近，只往上一點開始打，避免打到樹冠。
                    float up = onNavMesh ? 1.5f : GroundRayHeight;
                    var origin = position + Vector3.up * up;
                    if (owner.GetPhysicsScene().Raycast(origin, Vector3.down, out var hit,
                        up * 2, GroundLayers, QueryTriggerInteraction.Ignore)) position.y = hit.point.y;
                    else if (!onNavMesh) continue;
                }
                if (agent != null)
                {
                    var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
                    if (!NavMesh.SamplePosition(position, out var navHit, 2f, filter)) continue;
                    position = navHit.position;
                }
                else if (!onNavMesh && NavMesh.SamplePosition(position, out var appleHit, 2f, NavMesh.AllAreas))
                {
                    // Box 模式的蘋果也盡量放在 NPC／玩家走得到的地方。
                    position.x = appleHit.position.x;
                    position.z = appleHit.position.z;
                }
                position.y += heightOffset;

                var candidate = position;
                if (hasClearPoint && SpawnPointClearRadius > 0 &&
                    new Vector2(clearPoint.x - candidate.x, clearPoint.z - candidate.z).sqrMagnitude
                    < SpawnPointClearRadius * SpawnPointClearRadius) continue;
                // 只比較中心水平距離，不代表完整碰撞檢查。
                if (spacedFrom.Exists(p => new Vector2(p.x - candidate.x, p.z - candidate.z).sqrMagnitude
                    < spacing * spacing)) continue;
                return true;
            }
            position = default;
            return false;
        }

        public static void DespawnFor(NetworkRunner runner)
        {
            if (!runner.IsServer || runner.SceneManager is not NetworkSceneManagerDefault manager) return;
            foreach (var root in manager.MainRunnerScene.GetRootGameObjects())
                foreach (var spawner in root.GetComponentsInChildren<RandomNPCSpawner>(true))
                {
                    spawner.ClearGenerated();
                    spawner.owner = null;
                }
        }

        void OnDrawGizmosSelected()
        {
            if (Area != SpawnArea.Box) return;
            Gizmos.color = Color.cyan;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0, transform.eulerAngles.y, 0), Vector3.one);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(Mathf.Abs(AreaSize.x), .1f, Mathf.Abs(AreaSize.y)));
        }
    }
}
