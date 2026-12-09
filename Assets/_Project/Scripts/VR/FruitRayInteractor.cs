using Oculus.Interaction;
using UnityEngine;

/// <summary>
/// Filters SDK rays: apples are never ray targets (they are eaten head-down), and UI belonging to another
/// local Runner's rig (Multi-Peer tests) is ignored. Rays stay usable for this player's own UI, e.g. GameMenu.
/// </summary>
public sealed class FruitRayInteractor : MonoBehaviour, IGameObjectFilter
{
    [SerializeField, Tooltip("Kept for prefab compatibility.")]
    private RayInteractor rayInteractor;
    [SerializeField, Tooltip("Kept for prefab compatibility; apples are no longer collected by trigger presses.")]
    private ControllerSelector selector;
    private ConnectionManager owner;

    public bool Filter(GameObject candidate)
    {
        if (candidate == null || candidate.GetComponentInParent<FruitPickup>() != null) return false;
        if (owner == null) owner = GetComponentInParent<ConnectionManager>();
        var client = candidate.GetComponentInParent<ConnectionManager>();
        return client == null || client == owner;
    }
}
