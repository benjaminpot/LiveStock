using Fusion;
using LiveStock.MotionRecording;
using LiveStock.NpcMotion;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Animations.Rigging;

namespace LiveStock.Multiplayer
{
    /// <summary>
    /// NPC 羊分組動畫的網路狀態：每個頻道只在換動畫時改變（動畫編號、起播秒數、起播 Tick），
    /// Client 用相同的動畫清單在本地播放，取代每個 Tick 同步三個 IK Target 的姿態。
    /// </summary>
    public struct SheepMotionNetState : INetworkStruct
    {
        public byte Group;      // 255 = 尚未選組
        public byte HeadClip;   // 255 = 回到預設姿勢
        public byte HeadSerial; // 每次換動畫遞增，連續抽到同一個動畫時也能分辨
        public ushort HeadTime; // 起播時已播放的秒數，單位 0.01 秒
        public int HeadTick;    // Server 寫入時的 Tick，Client 用來補上經過的時間
        public byte HandsClip;
        public byte HandsSerial;
        public ushort HandsTime;
        public int HandsTick;
    }

    /// <summary>
    /// 限制網路 NPC 只能由 State Authority 執行 AI 與 NavMesh 移動。
    /// Client 上的複本只接收 NetworkTransform 同步，避免本地尋路與網路位置互相爭搶。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkObject))]
    [RequireComponent(typeof(NavMeshAgent))]
    public sealed partial class NetworkNpcAuthorityGate : NetworkBehaviour
    {
        [Header("受權限控制的元件")]
        [SerializeField] private AnimalNPC animalNpc; // 只允許權威端執行需求判斷與選擇目的地。
        [SerializeField] private NavMeshAgent navMeshAgent; // 只允許權威端寫入 NPC 的位置與旋轉。

        [Header("低頻寬動作同步")]
        [SerializeField] private VRRecordingTargetPlayer playback;
        [SerializeField] private AnimalMotionController motionController;
        [Networked, OnChangedRender(nameof(ApplyMotionState))]
        public byte MotionIndex { get; private set; }

        [Header("分組動畫同步（有指定時取代上面的舊錄檔同步）")]
        [SerializeField] private SheepNpcMotionPlayer sheepMotion;
        [SerializeField] private SheepRandomMotionDirector motionDirector;
        [Networked, OnChangedRender(nameof(ApplySheepMotionState))]
        public SheepMotionNetState SheepMotion { get; private set; }

        [Header("Alpha 戰鬥")]
        [SerializeField, Min(1)] private int maxHealth = 1;
        [SerializeField, Min(0.1f)] private float respawnDelay = 3f;
        [SerializeField, Min(0.05f)] private float hitFlashDuration = 0.35f;
        [SerializeField] private AudioSource hitAudioSource;
        [SerializeField] private AudioClip[] hitSounds = System.Array.Empty<AudioClip>();
        [Networked, OnChangedRender(nameof(ApplyLifeState))]
        public int Health { get; private set; }
        [Networked] public byte LastHitSoundIndex { get; private set; }
        [Networked] private TickTimer HideTimer { get; set; }
        [Networked] private TickTimer RespawnTimer { get; set; }

        private bool authorityUpdatePosition;
        private bool authorityUpdateRotation;
        private bool referencesCached;
        private byte appliedMotion = byte.MaxValue;
        private NetworkTargetPose targetPose;
        private readonly int[] writtenSheepSerials = { -1, -1 };
        private long appliedSheepHead = -1;
        private long appliedSheepHands = -1;
        private bool warnedTargetPoseCapture;
        private Renderer[] renderers = System.Array.Empty<Renderer>();
        private Collider[] colliders = System.Array.Empty<Collider>();
        private bool[] rendererDefaults = System.Array.Empty<bool>();
        private bool[] colliderDefaults = System.Array.Empty<bool>();
        private MaterialPropertyBlock[] rendererDefaultBlocks = System.Array.Empty<MaterialPropertyBlock>();
        private MaterialPropertyBlock hitColorBlock;
        private bool hitFlashApplied;

        public bool IsHitFlashing => hitFlashApplied;
        public bool IsHitAudioPlaying => hitAudioSource != null && hitAudioSource.isPlaying;

        [ContextMenu("Network/Test damage (Server)")]
        private void TestDamage() => TryApplyDamage(1);

        private void Awake()
        {
            hitColorBlock = new MaterialPropertyBlock();
            CacheReferences();
            CachePresentation();
        }

        public override void Spawned()
        {
            CacheReferences();
            CachePresentation();
            bool hasAuthority = Object.HasStateAuthority;
            ApplyAuthorityState(hasAuthority);
            ApplyRigState();
            if (hasAuthority)
            {
                // Each spawn is a fresh prefab instance, so the fallback is always the prefab value.
                maxHealth = LiveStock.Config.ServerConfig.Int(LiveStock.Config.ServerConfigKeys.NpcMaxHealth, maxHealth, 1, 1000);
                respawnDelay = LiveStock.Config.ServerConfig.Float(LiveStock.Config.ServerConfigKeys.NpcRespawnDelay, respawnDelay, 0.1f, 600f);
                Health = Mathf.Max(1, maxHealth);
                MotionIndex = 0;
                LastHitSoundIndex = 0;
                ResetSheepMotionWrite();
            }
            ApplyMotionState();
            ApplySheepMotionState();
            ApplyLifeState();
        }

        public override void FixedUpdateNetwork()
        {
            if (!Object.HasStateAuthority || HasConfiguredRoundResult())
                return;

            if (Health <= 0)
            {
                if (RespawnTimer.Expired(Runner))
                {
                    HideTimer = TickTimer.None;
                    HitFlashTimer = TickTimer.None;
                    RespawnTimer = TickTimer.None;
                    Health = Mathf.Max(1, maxHealth);
                    ApplyLifeState();
                }
                return;
            }

            if (sheepMotion != null)
            {
                WriteSheepMotionState();
                return;
            }

            int index = motionController != null ? motionController.CurrentMotionIndex : -1;
            if (index >= 0 && index <= byte.MaxValue)
                MotionIndex = (byte)index;
        }

        public override void Render()
        {
            if (Object == null || !Object.IsValid || HasConfiguredRoundResult() || Health > 0)
                return;

            EnsureNormalDeathPose();
            bool visible = !HideTimer.Expired(Runner);
            SetRendererVisibility(visible);
            SetHitFlash(visible && !HitFlashTimer.ExpiredOrNotRunning(Runner));
        }

        /// <summary>
        /// 傷害只能由 State Authority 套用，避免 Client 偽造或重複送出擊殺。
        /// </summary>
        public bool TryApplyDamage(int amount)
        {
            if (amount <= 0 || Object == null || !Object.IsValid || !Object.HasStateAuthority || Health <= 0 || HasConfiguredRoundResult())
                return false;

            return ApplyDamageAsStateAuthority(amount);
        }

        private bool ApplyDamageAsStateAuthority(int amount)
        {
            if (amount <= 0 || Object == null || !Object.IsValid || !Object.HasStateAuthority || Health <= 0 || HasConfiguredRoundResult())
                return false;

            int newHealth = Mathf.Max(0, Health - amount);
            if (newHealth > 0)
            {
                Health = newHealth;
                return false;
            }

            int soundCount = hitSounds != null ? hitSounds.Length : 0;
            // 只在 State Authority 抽選一次，再把同一個索引送給所有玩家。
            LastHitSoundIndex = soundCount > 0
                ? (byte)UnityEngine.Random.Range(0, soundCount)
                : (byte)0;
            DeathStartTick = Runner.Tick.Raw;
            float flashSeconds = Mathf.Max(0.05f, hitFlashDuration);
            float visibleSeconds = HasDeathAnimation() ? deathMap.SheepDeathDuration : flashSeconds;
            HitFlashTimer = TickTimer.CreateFromSeconds(Runner, flashSeconds);
            HideTimer = TickTimer.CreateFromSeconds(Runner, visibleSeconds);
            RespawnTimer = TickTimer.CreateFromSeconds(Runner, visibleSeconds + Mathf.Max(0.1f, respawnDelay));
            Health = 0;
            RpcPlayHitFeedback(LastHitSoundIndex);
            ApplyLifeState();
            return true;
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = true)]
        private void RpcPlayHitFeedback(byte soundIndex)
        {
            if (HasConfiguredRoundResult()) return;
            CacheReferences();
            CachePresentation();
            if (hitAudioSource != null && hitSounds != null && hitSounds.Length > 0)
            {
                AudioClip clip = hitSounds[soundIndex % hitSounds.Length];
                if (clip != null)
                    hitAudioSource.PlayOneShot(clip);
            }

            bool visible = !HideTimer.Expired(Runner);
            SetRendererVisibility(visible);
            SetHitFlash(visible && !HitFlashTimer.ExpiredOrNotRunning(Runner));
        }

        private void CacheReferences()
        {
            if (referencesCached)
                return;

            if (animalNpc == null)
                animalNpc = GetComponent<AnimalNPC>();

            if (navMeshAgent == null)
                navMeshAgent = GetComponent<NavMeshAgent>();

            if (motionController == null)
                motionController = GetComponent<AnimalMotionController>();

            if (playback == null)
                playback = GetComponentInChildren<VRRecordingTargetPlayer>(true);

            if (sheepMotion == null)
                sheepMotion = GetComponent<SheepNpcMotionPlayer>();

            if (motionDirector == null)
                motionDirector = GetComponent<SheepRandomMotionDirector>();

            if (hitAudioSource == null)
                hitAudioSource = GetComponent<AudioSource>();

            // 記住 prefab 原本的移動設定，讓權威端不會被這個網路門衛改變。
            if (navMeshAgent != null)
            {
                authorityUpdatePosition = navMeshAgent.updatePosition;
                authorityUpdateRotation = navMeshAgent.updateRotation;
            }

            referencesCached = true;
            targetPose = GetComponent<NetworkTargetPose>();
        }

        private void CachePresentation()
        {
            if (renderers.Length > 0 || colliders.Length > 0)
                return;

            renderers = GetComponentsInChildren<Renderer>(true);
            colliders = GetComponentsInChildren<Collider>(true);
            rendererDefaults = System.Array.ConvertAll(renderers, item => item.enabled);
            colliderDefaults = System.Array.ConvertAll(colliders, item => item.enabled);
            rendererDefaultBlocks = new MaterialPropertyBlock[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                rendererDefaultBlocks[i] = new MaterialPropertyBlock();
                if (renderers[i] != null)
                    renderers[i].GetPropertyBlock(rendererDefaultBlocks[i]);
            }
        }

        private void ApplyRigState()
        {
            bool useSheepMotion = sheepMotion != null;
            if (playback != null)
                playback.enabled = !useSheepMotion && (targetPose == null || Object.HasStateAuthority);

            foreach (var rigBuilder in GetComponentsInChildren<RigBuilder>(true))
                rigBuilder.enabled = true;
            foreach (var solver in GetComponentsInChildren<RootMotion.SolverManager>(true))
                solver.enabled = true;
            foreach (var animator in GetComponentsInChildren<Animator>(true))
            {
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.enabled = true;
            }

            if (motionController != null)
                motionController.enabled = !useSheepMotion && Object.HasStateAuthority;

            if (useSheepMotion)
            {
                // Server 自己抽動畫並寫入網路狀態；Client 只照網路狀態播放。
                sheepMotion.enabled = true;
                sheepMotion.AutoPick = Object.HasStateAuthority;
                if (motionDirector != null)
                    motionDirector.enabled = Object.HasStateAuthority;

                if (targetPose != null && targetPose.CaptureOnServer && !warnedTargetPoseCapture)
                {
                    warnedTargetPoseCapture = true;
                    Debug.LogWarning($"[{name}] 已改用分組動畫同步，請關閉 NetworkTargetPose 的 Capture On Server，避免重複傳送 IK Target。", targetPose);
                }
            }
        }

        private void ApplyMotionState()
        {
            if (HasConfiguredRoundResult()) return;
            if (Object == null || !Object.IsValid || Object.HasStateAuthority || Health <= 0 ||
                sheepMotion != null || playback == null || targetPose != null || appliedMotion == MotionIndex)
                return;

            if (playback.motions == null || MotionIndex >= playback.motions.Count)
                return;

            appliedMotion = MotionIndex;
            playback.Play(MotionIndex);
        }

        private void ApplyLifeState()
        {
            if (HasConfiguredRoundResult()) return;
            CacheReferences();
            CachePresentation();
            bool alive = Health > 0;
            if (alive) EndNormalDeathPose();
            else EnsureNormalDeathPose();

            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null)
                    colliders[i].enabled = alive && colliderDefaults[i];

            if (!alive)
            {
                bool showFlash = Object != null && Object.IsValid && !HideTimer.Expired(Runner);
                SetRendererVisibility(showFlash);
                SetHitFlash(showFlash && !HitFlashTimer.ExpiredOrNotRunning(Runner));
                if (animalNpc != null) animalNpc.enabled = false;
                if (motionController != null) motionController.enabled = false;
                if (motionDirector != null) motionDirector.enabled = false;
                if (playback != null) playback.Pause();
                if (navMeshAgent != null && navMeshAgent.enabled)
                {
                    if (navMeshAgent.isOnNavMesh)
                    {
                        navMeshAgent.isStopped = true;
                        navMeshAgent.ResetPath();
                    }
                    navMeshAgent.enabled = false;
                }
                return;
            }

            SetHitFlash(false);
            SetRendererVisibility(true);
            ApplyAuthorityState(Object != null && Object.IsValid && Object.HasStateAuthority);
            ApplyRigState();
            appliedMotion = byte.MaxValue;
            ApplyMotionState();
            appliedSheepHead = appliedSheepHands = -1;
            ResetSheepMotionWrite();
            ApplySheepMotionState();
        }

        private void ResetSheepMotionWrite()
        {
            writtenSheepSerials[0] = writtenSheepSerials[1] = -1;
        }

        /// <summary>Server：播放器換動畫時才更新網路狀態，沒有變化的 Tick 不會產生傳輸。</summary>
        private void WriteSheepMotionState()
        {
            if (!sheepMotion.IsReady)
                return;

            SheepMotionNetState state = SheepMotion;
            bool changed = false;

            int groupIndex = sheepMotion.CurrentGroupIndex;
            byte group = groupIndex >= 0 && groupIndex < byte.MaxValue ? (byte)groupIndex : byte.MaxValue;
            if (state.Group != group)
            {
                state.Group = group;
                changed = true;
            }

            int tick = Mathf.Max(1, Runner.Tick.Raw);
            changed |= CaptureSheepChannel(SheepMotionChannel.Head, tick,
                ref state.HeadClip, ref state.HeadSerial, ref state.HeadTime, ref state.HeadTick);
            changed |= CaptureSheepChannel(SheepMotionChannel.Hands, tick,
                ref state.HandsClip, ref state.HandsSerial, ref state.HandsTime, ref state.HandsTick);

            if (changed)
                SheepMotion = state;
        }

        private bool CaptureSheepChannel(SheepMotionChannel channel, int tick,
            ref byte clip, ref byte serial, ref ushort time, ref int startTick)
        {
            int ch = (int)channel;
            if (!sheepMotion.TryGetChannel(channel, out byte currentClip, out float seconds, out int currentSerial) ||
                currentSerial == writtenSheepSerials[ch])
                return false;

            writtenSheepSerials[ch] = currentSerial;
            clip = currentClip;
            serial = (byte)(currentSerial & 0xFF);
            time = (ushort)Mathf.Clamp(Mathf.RoundToInt(seconds * 100f), 0, ushort.MaxValue);
            startTick = tick;
            return true;
        }

        /// <summary>Client：收到新的動畫編號時，補上從 Server 起播到現在經過的時間後播放。</summary>
        private void ApplySheepMotionState()
        {
            if (HasConfiguredRoundResult()) return;
            if (sheepMotion == null || Object == null || !Object.IsValid || Object.HasStateAuthority || Health <= 0)
                return;

            SheepMotionNetState state = SheepMotion;
            sheepMotion.SetRemoteGroup(state.Group == byte.MaxValue ? -1 : state.Group);
            ApplySheepChannel(SheepMotionChannel.Head, state.HeadClip, state.HeadSerial, state.HeadTime, state.HeadTick, ref appliedSheepHead);
            ApplySheepChannel(SheepMotionChannel.Hands, state.HandsClip, state.HandsSerial, state.HandsTime, state.HandsTick, ref appliedSheepHands);
        }

        private void ApplySheepChannel(SheepMotionChannel channel, byte clip, byte serial, ushort time, int startTick, ref long applied)
        {
            if (startTick <= 0)
                return;

            long key = ((long)startTick << 8) | serial;
            if (key == applied)
                return;

            applied = key;
            float elapsed = Mathf.Max(0f, (Runner.Tick.Raw - startTick) * Runner.DeltaTime);
            sheepMotion.ApplyRemote(channel, clip, time * 0.01f + elapsed);
        }

        private void SetRendererVisibility(bool visible)
        {
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] != null)
                    renderers[i].enabled = visible && rendererDefaults[i];
        }

        private void SetHitFlash(bool active)
        {
            if (hitFlashApplied == active)
                return;

            hitColorBlock ??= new MaterialPropertyBlock();

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer item = renderers[i];
                if (item == null)
                    continue;

                MaterialPropertyBlock defaultBlock = i < rendererDefaultBlocks.Length
                    ? rendererDefaultBlocks[i]
                    : null;
                item.SetPropertyBlock(defaultBlock);
                if (!active)
                    continue;

                hitColorBlock.Clear();
                item.GetPropertyBlock(hitColorBlock);
                hitColorBlock.SetColor("_BaseColor", Color.red);
                hitColorBlock.SetColor("_Color", Color.red);
                item.SetPropertyBlock(hitColorBlock);
            }

            hitFlashApplied = active;
        }

        /// <summary>讓 NavMeshAgent 的內部位置對齊目前 Transform（找不到附近 NavMesh 時保留原狀並警告）。</summary>
        private void WarpAgentToTransform()
        {
            if (navMeshAgent == null || !navMeshAgent.enabled)
                return;

            Vector3 position = transform.position;
            var filter = new NavMeshQueryFilter { agentTypeID = navMeshAgent.agentTypeID, areaMask = navMeshAgent.areaMask };
            if (NavMesh.SamplePosition(position, out NavMeshHit hit, 2f, filter))
                position = hit.position;
            if (!navMeshAgent.Warp(position))
                Debug.LogWarning($"[{name}] NavMeshAgent 無法 Warp 到生成點 {transform.position}；請確認該處有 NavMesh。", this);
        }

        private void ApplyAuthorityState(bool hasStateAuthority)
        {
            if (animalNpc != null)
                animalNpc.enabled = hasStateAuthority;

            if (navMeshAgent == null)
                return;

            if (hasStateAuthority)
            {
                // Dedicated Server 是移動的唯一來源，保留 prefab 原本的 NavMesh 設定。
                navMeshAgent.enabled = true;
                navMeshAgent.updatePosition = authorityUpdatePosition;
                navMeshAgent.updateRotation = authorityUpdateRotation;
                // Fusion 先在 prefab 原點 Instantiate、之後才移到生成點；Agent 已在原點綁上 NavMesh，
                // 不 Warp 的話會把 Transform 拉回地圖中央，所有 NPC 擠在同一處。
                WarpAgentToTransform();
                return;
            }

            // Client 可能在 Spawned 前已經由 AnimalNPC.Start 設定路徑，因此先清掉路徑再關閉 Agent。
            if (navMeshAgent.enabled && navMeshAgent.isOnNavMesh)
            {
                navMeshAgent.isStopped = true;
                navMeshAgent.ResetPath();
            }

            // Client 的 Transform 只交給 NetworkTransform，不再讓 NavMeshAgent 產生第二個位置寫入者。
            navMeshAgent.updatePosition = false;
            navMeshAgent.updateRotation = false;
            navMeshAgent.enabled = false;
        }
    }
}
