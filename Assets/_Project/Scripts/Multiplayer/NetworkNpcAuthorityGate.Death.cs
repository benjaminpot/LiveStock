using Fusion;
using UnityEngine;

namespace LiveStock.Multiplayer
{
    public sealed partial class NetworkNpcAuthorityGate
    {
        [Networked] int DeathStartTick { get; set; }
        [Networked] TickTimer HitFlashTimer { get; set; }
        MapNetworkSetup deathMap;
        SheepDeathPose normalDeathPose;

        bool HasDeathAnimation()
        {
            if (deathMap == null)
                deathMap = FlowSceneMarker.For(Runner)?.GetComponent<MapNetworkSetup>();
            return deathMap != null && deathMap.SheepDeathClip != null
                && deathMap.SheepDeathDuration > 0f && transform.Find("Base_joint") != null;
        }

        void EnsureNormalDeathPose()
        {
            if (normalDeathPose != null || Health > 0 || presentingResult || !HasDeathAnimation()) return;
            normalDeathPose = new SheepDeathPose(gameObject, transform.Find("Base_joint"),
                deathMap.SheepDeathClip, deathMap.SheepDeathOffset);
        }

        void SampleNormalDeathPose()
        {
            if (Object == null || !Object.IsValid || Health > 0 || presentingResult) return;
            EnsureNormalDeathPose();
            if (normalDeathPose == null) return;
            float elapsed = Mathf.Max(0f, (Runner.Tick.Raw - DeathStartTick) * Runner.DeltaTime);
            normalDeathPose.Sample(elapsed * deathMap.SheepDeathPlaybackSpeed);
        }

        void EndNormalDeathPose()
        {
            normalDeathPose?.Restore();
            normalDeathPose = null;
        }
    }
}
