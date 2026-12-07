using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Marks one escape gate location for <see cref="EscapeGateGuide"/>. Place one at each gate in the map.</summary>
[DisallowMultipleComponent]
public sealed class EscapeGateMarker : MonoBehaviour
{
    static readonly List<EscapeGateMarker> instances = new();

    void OnEnable() => instances.Add(this);
    void OnDisable() => instances.Remove(this);

    /// <summary>Finds the nearest enabled marker by horizontal distance inside one scene copy.</summary>
    public static EscapeGateMarker Nearest(Scene scene, Vector3 from, out float distance)
    {
        EscapeGateMarker best = null;
        float bestSq = float.MaxValue;
        foreach (var marker in instances)
        {
            if (marker == null || marker.gameObject.scene != scene) continue;
            Vector3 offset = marker.transform.position - from;
            offset.y = 0f;
            if (offset.sqrMagnitude < bestSq) { bestSq = offset.sqrMagnitude; best = marker; }
        }
        distance = best != null ? Mathf.Sqrt(bestSq) : 0f;
        return best;
    }

    void OnDrawGizmos()
    {
        Gizmos.color = new Color(1f, .8f, .1f, .9f);
        Gizmos.DrawWireSphere(transform.position, .5f);
        Gizmos.DrawLine(transform.position, transform.position + Vector3.up * 3f);
    }
}
