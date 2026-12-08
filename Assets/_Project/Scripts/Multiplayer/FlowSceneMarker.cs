using Fusion;
using UnityEngine;
using System.Collections.Generic;

/// <summary>Identifies the stage and local VR standing point inside one Runner's scene.</summary>
public sealed class FlowSceneMarker : MonoBehaviour
{
    const float VRSpawnSpacing = 2.5f;
    [Tooltip("1 = Lobby, 2 = MainGame. This is a local scene marker, not network authority.")]
    public int Stage = 1;
    public Transform VRSpawnPoint;
    [Tooltip("可選：VR 玩家的隨機重生點。有設定時，Server 每次載入場景會替每位 VR 玩家隨機分配一個不重複的點；留空則沿用 VRSpawnPoint 排成一列。")]
    public Transform[] RandomSpawnPoints = System.Array.Empty<Transform>();

    /// <summary>Number of assigned random spawn points; zero means the legacy single-line layout.</summary>
    public int RandomSpawnCount
    {
        get
        {
            int count = 0;
            if (RandomSpawnPoints != null) foreach (var point in RandomSpawnPoints) if (point != null) count++;
            return count;
        }
    }
    public bool HasRandomSpawns => RandomSpawnCount > 0;

    /// <summary>Position <paramref name="lineIndex"/> (0-based) in the single-line layout beside VRSpawnPoint.</summary>
    public Vector3 VRSpawnPosition(int lineIndex) => VRSpawnPoint.position
        + VRSpawnPoint.rotation * (Vector3.right * Mathf.Max(0, lineIndex) * VRSpawnSpacing);

    /// <summary>
    /// Resolves a VR start pose from the Server-assigned <paramref name="randomSlot"/>. With random points,
    /// slots beyond the point count reuse points with a sideways offset so extra players never overlap; without
    /// them the slot is the place in the line. A missing slot (-1) falls back to the PlayerId.
    /// </summary>
    public void GetVRSpawnPose(int playerId, int randomSlot, out Vector3 position, out Quaternion rotation)
    {
        int count = RandomSpawnCount;
        if (count == 0 || randomSlot < 0)
        {
            position = VRSpawnPosition(randomSlot >= 0 ? randomSlot : playerId - 1);
            rotation = VRSpawnPoint.rotation;
            return;
        }
        Transform point = null;
        int index = randomSlot % count;
        foreach (var candidate in RandomSpawnPoints)
            if (candidate != null && index-- == 0) { point = candidate; break; }
        rotation = point.rotation;
        position = point.position + rotation * (Vector3.right * (randomSlot / count) * VRSpawnSpacing);
    }

    void OnDrawGizmos()
    {
        if (RandomSpawnPoints == null) return;
        Gizmos.color = new Color(.2f, .9f, .4f, .8f);
        foreach (var point in RandomSpawnPoints)
        {
            if (point == null) continue;
            Gizmos.DrawWireSphere(point.position + Vector3.up * .5f, .5f);
            Gizmos.DrawLine(point.position + Vector3.up * .5f, point.position + Vector3.up * .5f + point.forward);
        }
    }
    static readonly List<FlowSceneMarker> instances = new();
    void Awake() => instances.Add(this);
    void OnDestroy() => instances.Remove(this);

    /// <summary>Finds only the marker belonging to this Runner, including Multi-Peer scene copies.</summary>
    public static FlowSceneMarker For(NetworkRunner runner)
    {
        if (runner == null || runner.SceneManager is not NetworkSceneManagerDefault manager) return null;
        var scene = manager.MainRunnerScene;
        if (!scene.IsValid() || !scene.isLoaded) return null;
        // Input and room checks run every frame/tick. Search registered markers rather than the whole farm hierarchy.
        foreach (var marker in instances)
            if (marker != null && marker.gameObject.scene == scene
                && (runner.Config.PeerMode != NetworkProjectConfig.PeerModes.Multiple
                    || NetworkRunner.GetRunnerForGameObject(marker.gameObject) == runner)) return marker;
        return null;
    }
}
