using Fusion;
using UnityEngine;

/// <summary>Local gate display and geometry; NetworkWorld owns the replicated state.</summary>
[DisallowMultipleComponent]
public sealed class NetworkEscapeGate : MonoBehaviour
{
    Animator gateAnimator;
    bool displayedOpen;

    void Awake() => gateAnimator = GetComponent<Animator>();

    public void ShowOpen(bool opening, TickTimer timer, NetworkRunner runner)
    {
        if (gateAnimator == null || displayedOpen == opening) return;
        displayedOpen = opening;
        gateAnimator.SetBool("Open", opening);
        if (!opening) { gateAnimator.Play("Closed", 0, 0f); return; }
        float remaining = timer.RemainingTime(runner) ?? 0f;
        if (remaining <= 0f) gateAnimator.Play("Open", 0, 1f);
        else gateAnimator.Play("Opening", 0, Mathf.Clamp01(1f - remaining / 2f));
    }

    public bool TryCross(Vector3 previous, Vector3 current)
    {
        if (Mathf.Abs(current.y - transform.position.y) > 2.5f) return false;
        Vector3 outward = transform.position;
        outward.y = 0;
        if (outward.sqrMagnitude < 1f) return false;
        outward.Normalize();
        Vector3 offset = transform.position;
        offset.y = current.y;
        float before = Vector3.Dot(previous - offset, outward);
        float after = Vector3.Dot(current - offset, outward);
        if (before > 0 || after <= 0 || after - before < .001f) return false;
        float crossing = -before / (after - before);
        Vector3 at = Vector3.Lerp(previous, current, crossing);
        Vector3 sideways = Vector3.Cross(Vector3.up, outward);
        return Mathf.Abs(Vector3.Dot(at - offset, sideways)) <= 2f;
    }
}
