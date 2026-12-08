using Fusion;
using UnityEngine;

namespace LiveStock.Skins
{
    /// <summary>
    /// 同步羊外觀：Server 在生成前（onBeforeSpawned）寫入 <see cref="SkinIndex"/>，
    /// 所有 Client（含晚加入的）在 Spawned 與數值變更時套用到 <see cref="SheepSkinApplier"/>。
    /// 用在 NPC_sheep_V6 與 NetworkVRSheep。玩家可在 Lobby 階段用 <see cref="RequestChange"/> 改外觀。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("LiveStock/Sheep Skin Sync")]
    public sealed class SheepSkinSync : NetworkBehaviour
    {
        [Networked, OnChangedRender(nameof(ApplyCurrent))]
        public byte SkinIndex { get; private set; }

        SheepSkinApplier applier;

        SheepSkinApplier Applier
        {
            get
            {
                if (applier == null && !TryGetComponent(out applier))
                    applier = gameObject.AddComponent<SheepSkinApplier>();
                return applier;
            }
        }

        /// <summary>Server：設定外觀；可在 onBeforeSpawned 或之後呼叫。不合法的 index 改用預設外觀。</summary>
        public void SetSkinAsServer(int index)
        {
            if (Object == null || !Object.HasStateAuthority) return;
            var catalog = SheepSkinCatalog.Load();
            if (catalog != null) index = catalog.Sanitize(index);
            SkinIndex = (byte)Mathf.Clamp(index, 0, byte.MaxValue);
            ApplyCurrent();
        }

        public override void Spawned() => ApplyCurrent(); // OnChangedRender 不會在第一次生成時執行。

        void ApplyCurrent() => Applier.Apply(SkinIndex);

        /// <summary>本機玩家在 Lobby 要求換外觀；Server 驗證後寫入，並同步存成這台裝置的偏好。</summary>
        public void RequestChange(int index)
        {
            if (Object == null || !Object.IsValid || !Object.HasInputAuthority) return;
            var catalog = SheepSkinCatalog.Load();
            if (catalog == null || !catalog.IsPlayerSelectable(index)) return;
            var state = LobbySessionState.For(Runner);
            if (state != null && state.Phase != LobbySessionState.SessionPhase.Lobby) return;
            SheepSkinChoice.Set(index);
            RPC_RequestChange((byte)index);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        void RPC_RequestChange(byte index, RpcInfo info = default)
        {
            if (info.Source != Object.InputAuthority && info.Source != PlayerRef.None) return;
            var catalog = SheepSkinCatalog.Load();
            if (catalog == null || !catalog.IsPlayerSelectable(index)) return;
            // 開局後換外觀等於瞬間「變裝」躲 CCTV，只允許在 Lobby。
            var state = LobbySessionState.For(Runner);
            if (state != null && state.Phase != LobbySessionState.SessionPhase.Lobby) return;
            SetSkinAsServer(index);
        }
    }
}
