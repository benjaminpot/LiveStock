using Fusion;
using UnityEngine;

/// <summary>Server-authoritative escape plane. Put one component at each open gate threshold.</summary>
[DisallowMultipleComponent]
public sealed class NetworkEscapeGate : NetworkBehaviour
{
    [SerializeField] Animator gateAnimator;
    [SerializeField] Transform threshold;
    [SerializeField, Min(.1f)] float openingDuration = 2f;
    [SerializeField, Min(.1f)] float halfWidth = 2f;
    [Networked] public TickTimer OpenTimer { get; private set; }
    [Networked] public NetworkBool IsOpen { get; private set; }

    public override void FixedUpdateNetwork()
    {
        if (Object == null || !Object.IsValid) return;
        if (Object.HasStateAuthority && !IsOpen && NetworkWorld.For(Runner)?.MissionComplete == true)
        {
            IsOpen = true;
            OpenTimer = TickTimer.CreateFromSeconds(Runner, openingDuration);
            gateAnimator?.SetBool("Open", true);
        }
    }

    public override void Render()
    {
        if (!IsOpen) return;
        gateAnimator?.SetBool("Open", true);
    }

    public void ResetGate()
    {
        if (!Object.HasStateAuthority) return;
        IsOpen = false;
        OpenTimer = default;
        gateAnimator?.SetBool("Open", false);
    }

    public bool TryCross(Vector3 from, Vector3 to, out float t)
    {
        t = 0;
        if (!IsOpen || !OpenTimer.ExpiredOrNotRunning(Runner) || threshold == null) return false;
        Vector3 normal = threshold.forward;
        float before = Vector3.Dot(from - threshold.position, normal);
        float after = Vector3.Dot(to - threshold.position, normal);
        if (before > 0 || after <= 0 || Mathf.Abs(before - after) < .001f) return false;
        t = -before / (after - before);
        Vector3 crossing = Vector3.Lerp(from, to, t);
        return Mathf.Abs(Vector3.Dot(crossing - threshold.position, threshold.right)) <= halfWidth
            && Mathf.Abs(Vector3.Dot(crossing - threshold.position, Vector3.up)) <= 1.5f;
    }
}
