using System.Collections.Generic;
using System.Linq;
using Oculus.Interaction.Locomotion;
using UnityEngine;

/// <summary>Moves the eliminated VR client's local camera behind living VR avatars.</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(ConnectionManager))]
public sealed class VRSpectatorController : MonoBehaviour
{
    [SerializeField, Min(0f)] private float followDistance = 2.5f;
    [SerializeField, Min(0f)] private float followHeight = 1.6f;

    private ConnectionManager owner;
    private VRClientPoseSource poseSource;
    private FirstPersonLocomotor[] locomotors;
    private bool[] locomotorDefaults;
    private readonly List<VRNetworkAvatar> candidates = new();
    private VRNetworkAvatar target;
    private bool spectating;
    private float nextRefresh;

    public string TargetLabel => IsValid(target) ? $"玩家 {target.Player}" : "等待存活玩家";

    private void Awake()
    {
        owner = GetComponent<ConnectionManager>();
        poseSource = GetComponent<VRClientPoseSource>();
        locomotors = GetComponentsInChildren<FirstPersonLocomotor>(true);
        locomotorDefaults = locomotors.Select(item => item != null && item.enabled).ToArray();
    }

    public void BeginSpectating()
    {
        if (owner == null || owner.IsDesktop) return;
        spectating = true;
        for (int i = 0; i < locomotors.Length; i++)
            if (locomotors[i] != null) locomotors[i].enabled = false;
        RefreshCandidates();
        target = candidates.Count > 0 ? candidates[0] : null;
    }

    public void EndSpectating()
    {
        spectating = false;
        target = null;
        for (int i = 0; i < locomotors.Length; i++)
            if (locomotors[i] != null) locomotors[i].enabled = locomotorDefaults[i];
    }

    private void Update()
    {
        if (!spectating || owner == null || !owner.IsConnected) return;

        if (OVRInput.GetDown(OVRInput.Button.Three, OVRInput.Controller.LTouch)) Cycle(-1);
        if (OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch)) Cycle(1);
        if (Time.unscaledTime >= nextRefresh || !IsValid(target))
        {
            nextRefresh = Time.unscaledTime + 0.25f;
            RefreshCandidates();
            if (!IsValid(target)) target = candidates.Count > 0 ? candidates[0] : null;
        }
    }

    private void LateUpdate()
    {
        if (!spectating || !IsValid(target) || poseSource == null || poseSource.RigRoot == null) return;
        var root = poseSource.RigRoot;
        Quaternion heading = Quaternion.Euler(0f, target.transform.eulerAngles.y, 0f);
        root.SetPositionAndRotation(target.transform.position + heading * new Vector3(0f, followHeight, -followDistance), heading);
    }

    private void Cycle(int direction)
    {
        RefreshCandidates();
        if (candidates.Count == 0) { target = null; return; }
        int index = candidates.IndexOf(target);
        if (index < 0) index = direction > 0 ? -1 : 0;
        index = (index + direction + candidates.Count) % candidates.Count;
        target = candidates[index];
    }

    private void RefreshCandidates()
    {
        candidates.Clear();
        if (owner == null || !owner.IsConnected) return;
        candidates.AddRange(FindObjectsByType<VRNetworkAvatar>(FindObjectsSortMode.None)
            .Where(avatar => IsValid(avatar) && avatar.Runner == owner.Runner && avatar.Player != owner.Runner.LocalPlayer)
            .OrderBy(avatar => avatar.Player.ToString()));
    }

    private static bool IsValid(VRNetworkAvatar avatar) => avatar != null && avatar.Object != null && avatar.Object.IsValid;
}
