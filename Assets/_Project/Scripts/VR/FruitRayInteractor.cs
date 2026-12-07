using Oculus.Interaction;
using UnityEngine;

/// <summary>Filters SDK rays to this Runner's apples and reports the aimed apple for hint text.</summary>
public sealed class FruitRayInteractor : MonoBehaviour, IGameObjectFilter
{
    [SerializeField] private RayInteractor rayInteractor;
    [SerializeField, Tooltip("Kept for prefab compatibility; apples are no longer collected by trigger presses.")]
    private ControllerSelector selector;
    private ConnectionManager owner;
    private PlayerGameplay gameplay;

    bool Bind()
    {
        if (owner == null) owner = GetComponentInParent<ConnectionManager>();
        if (owner != null && gameplay == null) gameplay = owner.GetComponent<PlayerGameplay>();
        return owner != null && gameplay != null;
    }

    /// <summary>Prevents SDK ray registries from choosing another local Runner's apple or a hidden apple.</summary>
    public bool Filter(GameObject candidate)
    {
        if (!Bind()) return false;
        var fruit = candidate.GetComponentInParent<FruitPickup>();
        if (fruit == null)
        {
            var client = candidate.GetComponentInParent<ConnectionManager>();
            return client == null || client == owner;
        }
        return fruit.Object != null && fruit.Object.IsValid
            && fruit.Runner == owner.Runner && !fruit.IsCollected;
    }

    /// <summary>Offers the aimed apple for hint text. Eating itself is head-down and judged by the Server.</summary>
    void LateUpdate()
    {
        if (!Bind() || owner.IsDesktop || !gameplay.CanInteract) return;
        var target = rayInteractor.Interactable;
        var fruit = target != null ? target.GetComponentInParent<FruitPickup>() : null;
        if (fruit == null || !Filter(fruit.gameObject)) return;
        gameplay.OfferTarget(fruit);
    }
}
